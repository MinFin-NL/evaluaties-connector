using EvaluatiesConnector.Domain;
using EvaluatiesConnector.Domain.Domain;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pgvector;

namespace EvaluatiesConnector.Infrastructure.Postgres;

/// <summary>
///     A metadata record as stored in the evaluaties table: the domain metadata plus
///     the indexing-only fields (embedding, content hash).
/// </summary>
public class EvaluatieRecord
{
    public required EvaluatieMetadata Metadata { get; init; }
    public string? ContentHash { get; init; }
    public float[]? ContentVector { get; init; }
    public string? EmbeddingModel { get; init; }
}

/// <summary>
///     PostgreSQL store for evaluatie metadata (replaces the Azure AI Search evaluaties index).
///     Supports hybrid search: Dutch full-text search (tsvector) fused with pgvector
///     cosine similarity via reciprocal rank fusion.
/// </summary>
public class EvaluatieMetadataStore
{
    private const string Table = PostgresSchemaManager.EvaluatiesTable;

    private const string SelectColumns =
        "id, title, additional_info, source_url, status, research_type, completion_year, " +
        "departments, chapter, language, crawled_at, parsed_at, artifacts, parsed_document_urls";

    // Same columns qualified with the "f" alias, for queries that join (avoids ambiguous "id").
    private const string SelectColumnsQualified =
        "f.id, f.title, f.additional_info, f.source_url, f.status, f.research_type, f.completion_year, " +
        "f.departments, f.chapter, f.language, f.crawled_at, f.parsed_at, f.artifacts, f.parsed_document_urls";

    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger<EvaluatieMetadataStore> _logger;

    public EvaluatieMetadataStore(NpgsqlDataSource dataSource, ILogger<EvaluatieMetadataStore> logger)
    {
        _dataSource = dataSource;
        _logger = logger;
    }

    public async Task UpsertAsync(EvaluatieRecord record, CancellationToken ct = default)
    {
        var m = record.Metadata;

        await using var cmd = _dataSource.CreateCommand($"""
            INSERT INTO {Table}
                (id, title, additional_info, source_url, content_hash, status, research_type,
                 completion_year, departments, chapter, language, crawled_at, parsed_at,
                 artifacts, parsed_document_urls, content_vector, embedding_model, indexed_at)
            VALUES
                (@id, @title, @additionalInfo, @sourceUrl, @contentHash, @status, @researchType,
                 @completionYear, @departments, @chapter, @language, @crawledAt, @parsedAt,
                 @artifacts, @parsedDocumentUrls, @contentVector, @embeddingModel, now())
            ON CONFLICT (id) DO UPDATE SET
                title = EXCLUDED.title,
                additional_info = EXCLUDED.additional_info,
                source_url = EXCLUDED.source_url,
                content_hash = EXCLUDED.content_hash,
                status = EXCLUDED.status,
                research_type = EXCLUDED.research_type,
                completion_year = EXCLUDED.completion_year,
                departments = EXCLUDED.departments,
                chapter = EXCLUDED.chapter,
                language = EXCLUDED.language,
                crawled_at = EXCLUDED.crawled_at,
                parsed_at = EXCLUDED.parsed_at,
                artifacts = EXCLUDED.artifacts,
                parsed_document_urls = EXCLUDED.parsed_document_urls,
                content_vector = EXCLUDED.content_vector,
                embedding_model = EXCLUDED.embedding_model,
                indexed_at = now()
            """);

        cmd.Parameters.AddWithValue("id", m.Id);
        cmd.Parameters.AddWithValue("title", m.Title);
        cmd.Parameters.AddWithValue("additionalInfo", (object?)m.AdditionalInfo ?? DBNull.Value);
        cmd.Parameters.AddWithValue("sourceUrl", (object?)m.SourceUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("contentHash", (object?)record.ContentHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("status", (object?)m.Status ?? DBNull.Value);
        cmd.Parameters.AddWithValue("researchType", (object?)m.ResearchType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("completionYear", (object?)m.CompletionYear ?? DBNull.Value);
        cmd.Parameters.AddWithValue("departments", (object?)m.Departments ?? DBNull.Value);
        cmd.Parameters.AddWithValue("chapter", (object?)m.Chapter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("language", m.Language);
        cmd.Parameters.AddWithValue("crawledAt", AsUtc(m.CrawledAt));
        cmd.Parameters.AddWithValue("parsedAt", AsUtc(m.ParsedAt));
        cmd.Parameters.AddWithValue("artifacts", m.Artifacts.ToArray());
        cmd.Parameters.AddWithValue("parsedDocumentUrls", m.ParsedDocumentUrls.ToArray());
        cmd.Parameters.AddWithValue("contentVector",
            record.ContentVector is { Length: > 0 } ? new Vector(record.ContentVector) : DBNull.Value);
        cmd.Parameters.AddWithValue("embeddingModel", (object?)record.EmbeddingModel ?? DBNull.Value);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(string evaluationId, CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand($"DELETE FROM {Table} WHERE id = @id");
        cmd.Parameters.AddWithValue("id", evaluationId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<long> GetCountAsync(CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand($"SELECT count(*) FROM {Table}");
        var result = await cmd.ExecuteScalarAsync(ct);
        return (long)(result ?? 0L);
    }

    /// <summary>
    ///     Hybrid search over the metadata. With a query, full-text matches and vector
    ///     neighbours are fused via reciprocal rank fusion; structured filters always
    ///     restrict the candidate set. Pass a null/"*" query for pure filter enumeration.
    /// </summary>
    public async Task<List<EvaluatieMetadata>> SearchAsync(
        string? searchText,
        float[]? embedding,
        string[]? statuses,
        string[]? researchTypes,
        YearFilter? yearFilter,
        string? chapterContains,
        int limit = 1000,
        CancellationToken ct = default)
    {
        var (whereSql, parameters) = BuildFilterClause(statuses, researchTypes, yearFilter, chapterContains);

        var hasQuery = !string.IsNullOrWhiteSpace(searchText) && searchText != "*";
        string sql;

        if (!hasQuery)
        {
            sql = $"SELECT {SelectColumns} FROM {Table} {whereSql} ORDER BY completion_year DESC NULLS LAST, title LIMIT @limit";
        }
        else if (embedding is { Length: > 0 })
        {
            // Reciprocal rank fusion of full-text rank and vector distance rank.
            // The vector arm is capped at 200 neighbours, mirroring the previous
            // KNearestNeighborsCount so filtered enumeration isn't silently truncated.
            sql = $"""
                WITH filtered AS (
                    SELECT * FROM {Table} {whereSql}
                ),
                kw AS (
                    SELECT id, row_number() OVER (ORDER BY ts_rank_cd(fts, websearch_to_tsquery('dutch', @query)) DESC) AS rnk
                    FROM filtered
                    WHERE fts @@ websearch_to_tsquery('dutch', @query)
                    ORDER BY rnk
                    LIMIT @limit
                ),
                vec AS (
                    SELECT id, row_number() OVER (ORDER BY content_vector::halfvec(3072) <=> @embedding::halfvec(3072)) AS rnk
                    FROM filtered
                    WHERE content_vector IS NOT NULL
                    ORDER BY content_vector::halfvec(3072) <=> @embedding::halfvec(3072)
                    LIMIT 200
                )
                SELECT {SelectColumnsQualified}
                FROM filtered f
                JOIN (
                    SELECT coalesce(kw.id, vec.id) AS id,
                           coalesce(1.0 / (60 + kw.rnk), 0) + coalesce(1.0 / (60 + vec.rnk), 0) AS score
                    FROM kw FULL OUTER JOIN vec ON kw.id = vec.id
                ) ranked ON ranked.id = f.id
                ORDER BY ranked.score DESC
                LIMIT @limit
                """;
        }
        else
        {
            sql = $"""
                SELECT {SelectColumns}
                FROM {Table} {(whereSql.Length > 0 ? whereSql + " AND" : "WHERE")}
                     fts @@ websearch_to_tsquery('dutch', @query)
                ORDER BY ts_rank_cd(fts, websearch_to_tsquery('dutch', @query)) DESC
                LIMIT @limit
                """;
        }

        await using var cmd = _dataSource.CreateCommand(sql);
        foreach (var p in parameters)
            cmd.Parameters.Add(p);
        cmd.Parameters.AddWithValue("limit", limit);
        if (hasQuery)
            cmd.Parameters.AddWithValue("query", searchText!);
        if (hasQuery && embedding is { Length: > 0 })
            cmd.Parameters.AddWithValue("embedding", new Vector(embedding));

        var results = await ReadMetadataAsync(cmd, ct);
        _logger.LogInformation("Metadata search returned {Count} results", results.Count);
        return results;
    }

    /// <summary>
    ///     Fetches metadata for a specific set of evaluation ids.
    /// </summary>
    public async Task<List<EvaluatieMetadata>> GetByIdsAsync(
        IEnumerable<string> evaluationIds,
        CancellationToken ct = default)
    {
        var ids = evaluationIds.ToArray();
        if (ids.Length == 0)
            return new List<EvaluatieMetadata>();

        await using var cmd = _dataSource.CreateCommand(
            $"SELECT {SelectColumns} FROM {Table} WHERE id = ANY(@ids)");
        cmd.Parameters.AddWithValue("ids", ids);

        return await ReadMetadataAsync(cmd, ct);
    }

    /// <summary>
    ///     Resolves a budget-chapter match term (e.g. "IX Financiën") to the ids of all
    ///     evaluaties whose chapter contains it - including multi-chapter strings (IBOs).
    /// </summary>
    public async Task<List<string>> ResolveIdsByChapterAsync(string chapterContains, CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand(
            $"SELECT id FROM {Table} WHERE chapter ILIKE '%' || @term || '%'");
        cmd.Parameters.AddWithValue("term", chapterContains);

        var ids = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            ids.Add(reader.GetString(0));
        return ids;
    }

    private static (string whereSql, List<NpgsqlParameter> parameters) BuildFilterClause(
        string[]? statuses,
        string[]? researchTypes,
        YearFilter? yearFilter,
        string? chapterContains)
    {
        var clauses = new List<string>();
        var parameters = new List<NpgsqlParameter>();

        if (statuses is { Length: > 0 })
        {
            clauses.Add("status = ANY(@statuses)");
            parameters.Add(new NpgsqlParameter("statuses", statuses));
        }

        if (researchTypes is { Length: > 0 })
        {
            clauses.Add("research_type = ANY(@researchTypes)");
            parameters.Add(new NpgsqlParameter("researchTypes", researchTypes));
        }

        if (yearFilter != null)
        {
            var yearClause = PostgresFilterSql.YearClause(yearFilter, "completion_year");
            if (yearClause != null)
                clauses.Add(yearClause);
        }

        if (!string.IsNullOrWhiteSpace(chapterContains))
        {
            clauses.Add("chapter ILIKE '%' || @chapterTerm || '%'");
            parameters.Add(new NpgsqlParameter("chapterTerm", chapterContains));
        }

        var whereSql = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : string.Empty;
        return (whereSql, parameters);
    }

    private static async Task<List<EvaluatieMetadata>> ReadMetadataAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        var results = new List<EvaluatieMetadata>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            results.Add(new EvaluatieMetadata
            {
                Id = reader.GetString(0),
                Title = reader.GetString(1),
                AdditionalInfo = reader.IsDBNull(2) ? null : reader.GetString(2),
                SourceUrl = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                Status = reader.IsDBNull(4) ? null : reader.GetString(4),
                ResearchType = reader.IsDBNull(5) ? null : reader.GetString(5),
                CompletionYear = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                Departments = reader.IsDBNull(7) ? null : reader.GetString(7),
                Chapter = reader.IsDBNull(8) ? null : reader.GetString(8),
                Language = reader.IsDBNull(9) ? "nl" : reader.GetString(9),
                CrawledAt = reader.IsDBNull(10) ? default : reader.GetDateTime(10),
                ParsedAt = reader.IsDBNull(11) ? default : reader.GetDateTime(11),
                Artifacts = reader.GetFieldValue<string[]>(12).ToList(),
                ParsedDocumentUrls = reader.GetFieldValue<string[]>(13).ToList()
            });
        }

        return results;
    }

    private static object AsUtc(DateTime value)
    {
        if (value == default)
            return DBNull.Value;
        return value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
