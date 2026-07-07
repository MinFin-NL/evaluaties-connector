using EvaluatiesConnector.Domain;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pgvector;

namespace EvaluatiesConnector.Infrastructure.Postgres;

/// <summary>
///     A document chunk returned from search, with its relevance score.
/// </summary>
public class ChunkSearchHit
{
    public required TextChunk Chunk { get; init; }
    public float Score { get; init; }
}

/// <summary>
///     PostgreSQL store for document chunks (replaces the Azure AI Search documents index).
///     Content search uses Dutch full-text search; discovery additionally uses pgvector
///     cosine similarity on the chunk embeddings.
/// </summary>
public class DocumentChunkStore
{
    private const string Table = PostgresSchemaManager.DocumentChunksTable;

    private const string SelectColumns =
        "id, chunk_id, evaluation_id, evaluation_title, artifact_name, source_url, artifact_url, " +
        "chunk_index, content_chunk, page_numbers, section, heading, semantic_role, " +
        "organizations, locations, persons, dates, status, research_type, completion_year, " +
        "departments, chapter, parsed_document_url, language, semantic_elements";

    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger<DocumentChunkStore> _logger;

    public DocumentChunkStore(NpgsqlDataSource dataSource, ILogger<DocumentChunkStore> logger)
    {
        _dataSource = dataSource;
        _logger = logger;
    }

    /// <summary>
    ///     Upserts a batch of chunks (insert or full overwrite on id conflict).
    /// </summary>
    public async Task UpsertChunksAsync(IReadOnlyList<TextChunk> chunks, CancellationToken ct = default)
    {
        if (chunks.Count == 0)
        {
            _logger.LogWarning("No chunks to index");
            return;
        }

        const int batchSize = 500;
        for (var offset = 0; offset < chunks.Count; offset += batchSize)
        {
            await using var connection = await _dataSource.OpenConnectionAsync(ct);
            await using var batch = new NpgsqlBatch(connection);

            foreach (var chunk in chunks.Skip(offset).Take(batchSize))
                batch.BatchCommands.Add(CreateUpsertCommand(chunk));

            await batch.ExecuteNonQueryAsync(ct);
        }

        _logger.LogInformation("Upserted {ChunkCount} chunks into table {Table}", chunks.Count, Table);
    }

    private static NpgsqlBatchCommand CreateUpsertCommand(TextChunk chunk)
    {
        var cmd = new NpgsqlBatchCommand($"""
            INSERT INTO {Table}
                (id, chunk_id, evaluation_id, evaluation_title, artifact_name, source_url, artifact_url,
                 chunk_index, content_chunk, content_vector, embedding_model, embedding_dimensions,
                 page_numbers, section, heading, semantic_role, organizations, locations, persons, dates,
                 status, research_type, completion_year, departments, chapter, parsed_document_url,
                 language, semantic_elements, enriched_at, indexed_at)
            VALUES
                (@id, @chunkId, @evaluationId, @evaluationTitle, @artifactName, @sourceUrl, @artifactUrl,
                 @chunkIndex, @contentChunk, @contentVector, @embeddingModel, @embeddingDimensions,
                 @pageNumbers, @section, @heading, @semanticRole, @organizations, @locations, @persons, @dates,
                 @status, @researchType, @completionYear, @departments, @chapter, @parsedDocumentUrl,
                 @language, @semanticElements, @enrichedAt, now())
            ON CONFLICT (id) DO UPDATE SET
                chunk_id = EXCLUDED.chunk_id,
                evaluation_id = EXCLUDED.evaluation_id,
                evaluation_title = EXCLUDED.evaluation_title,
                artifact_name = EXCLUDED.artifact_name,
                source_url = EXCLUDED.source_url,
                artifact_url = EXCLUDED.artifact_url,
                chunk_index = EXCLUDED.chunk_index,
                content_chunk = EXCLUDED.content_chunk,
                content_vector = EXCLUDED.content_vector,
                embedding_model = EXCLUDED.embedding_model,
                embedding_dimensions = EXCLUDED.embedding_dimensions,
                page_numbers = EXCLUDED.page_numbers,
                section = EXCLUDED.section,
                heading = EXCLUDED.heading,
                semantic_role = EXCLUDED.semantic_role,
                organizations = EXCLUDED.organizations,
                locations = EXCLUDED.locations,
                persons = EXCLUDED.persons,
                dates = EXCLUDED.dates,
                status = EXCLUDED.status,
                research_type = EXCLUDED.research_type,
                completion_year = EXCLUDED.completion_year,
                departments = EXCLUDED.departments,
                chapter = EXCLUDED.chapter,
                parsed_document_url = EXCLUDED.parsed_document_url,
                language = EXCLUDED.language,
                semantic_elements = EXCLUDED.semantic_elements,
                enriched_at = EXCLUDED.enriched_at,
                indexed_at = now()
            """);

        cmd.Parameters.AddWithValue("id", chunk.Id);
        cmd.Parameters.AddWithValue("chunkId", (object?)chunk.ChunkId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("evaluationId", chunk.EvaluationId);
        cmd.Parameters.AddWithValue("evaluationTitle", (object?)chunk.EvaluationTitle ?? DBNull.Value);
        cmd.Parameters.AddWithValue("artifactName", (object?)chunk.ArtifactName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("sourceUrl", (object?)chunk.SourceUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("artifactUrl", (object?)chunk.ArtifactUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("chunkIndex", chunk.ChunkIndex);
        cmd.Parameters.AddWithValue("contentChunk", chunk.ContentChunk);
        cmd.Parameters.AddWithValue("contentVector",
            chunk.ContentVector is { Length: > 0 } ? new Vector(chunk.ContentVector) : DBNull.Value);
        cmd.Parameters.AddWithValue("embeddingModel", (object?)chunk.EmbeddingModel ?? DBNull.Value);
        cmd.Parameters.AddWithValue("embeddingDimensions", (object?)chunk.EmbeddingDimensions ?? DBNull.Value);
        cmd.Parameters.AddWithValue("pageNumbers", chunk.PageNumbers);
        cmd.Parameters.AddWithValue("section", (object?)chunk.Section ?? DBNull.Value);
        cmd.Parameters.AddWithValue("heading", (object?)chunk.Heading ?? DBNull.Value);
        cmd.Parameters.AddWithValue("semanticRole", (object?)chunk.SemanticRole ?? DBNull.Value);
        cmd.Parameters.AddWithValue("organizations", chunk.Organizations.ToArray());
        cmd.Parameters.AddWithValue("locations", chunk.Locations.ToArray());
        cmd.Parameters.AddWithValue("persons", chunk.Persons.ToArray());
        cmd.Parameters.AddWithValue("dates", chunk.Dates.ToArray());
        cmd.Parameters.AddWithValue("status", (object?)chunk.Status ?? DBNull.Value);
        cmd.Parameters.AddWithValue("researchType", (object?)chunk.ResearchType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("completionYear", (object?)chunk.CompletionYear ?? DBNull.Value);
        cmd.Parameters.AddWithValue("departments", (object?)chunk.Departments ?? DBNull.Value);
        cmd.Parameters.AddWithValue("chapter", (object?)chunk.Chapter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("parsedDocumentUrl", (object?)chunk.ParsedDocumentUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("language", chunk.Language);
        cmd.Parameters.AddWithValue("semanticElements", chunk.ElementsForIndex.ToArray());
        cmd.Parameters.AddWithValue("enrichedAt", (object?)chunk.EnrichedAt ?? DBNull.Value);
        return cmd;
    }

    /// <summary>
    ///     Deletes all chunks for an evaluation. Returns the number of deleted rows.
    /// </summary>
    public async Task<int> DeleteChunksForEvaluationAsync(string evaluationId, CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand($"DELETE FROM {Table} WHERE evaluation_id = @id");
        cmd.Parameters.AddWithValue("id", evaluationId);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<long> GetCountAsync(CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand($"SELECT count(*) FROM {Table}");
        var result = await cmd.ExecuteScalarAsync(ct);
        return (long)(result ?? 0L);
    }

    /// <summary>
    ///     Full-text content search with structured filters. No embeddings needed,
    ///     so content search keeps working without Azure OpenAI.
    /// </summary>
    public async Task<List<ChunkSearchHit>> SearchChunksAsync(
        string query,
        int limit,
        string[]? organizations = null,
        string[]? evaluationIds = null,
        string[]? researchTypes = null,
        YearFilter? yearFilter = null,
        CancellationToken ct = default)
    {
        var (filterSql, parameters) = BuildFilterClause(organizations, evaluationIds, researchTypes, yearFilter);

        var sql = $"""
            SELECT {SelectColumns},
                   ts_rank_cd(fts, websearch_to_tsquery('dutch', @query)) AS score
            FROM {Table}
            WHERE fts @@ websearch_to_tsquery('dutch', @query)
                  {filterSql}
            ORDER BY score DESC
            LIMIT @limit
            """;

        await using var cmd = _dataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("query", query);
        cmd.Parameters.AddWithValue("limit", limit);
        foreach (var p in parameters)
            cmd.Parameters.Add(p);

        var hits = new List<ChunkSearchHit>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            hits.Add(new ChunkSearchHit
            {
                Chunk = ReadChunk(reader),
                Score = reader.GetFloat(25)
            });
        }

        _logger.LogInformation("Content search returned {Count} chunks", hits.Count);
        return hits;
    }

    /// <summary>
    ///     Hybrid (full-text + vector) search that returns only the distinct evaluation ids
    ///     of matching chunks. Used by discovery to find evaluaties via their content.
    /// </summary>
    public async Task<HashSet<string>> SearchEvaluationIdsAsync(
        string query,
        float[] embedding,
        string[]? organizations,
        int chunkLimit = 50,
        CancellationToken ct = default)
    {
        var (filterSql, parameters) = BuildFilterClause(organizations, null, null, null);
        // BuildFilterClause emits "AND ..."; these subqueries have no preceding predicate.
        var whereSql = filterSql.Length > 0 ? "WHERE " + filterSql[4..] : string.Empty;

        var sql = $"""
            WITH kw AS (
                SELECT evaluation_id
                FROM {Table}
                WHERE fts @@ websearch_to_tsquery('dutch', @query)
                      {filterSql}
                ORDER BY ts_rank_cd(fts, websearch_to_tsquery('dutch', @query)) DESC
                LIMIT @chunkLimit
            ),
            vec AS (
                SELECT evaluation_id
                FROM {Table}
                {(whereSql.Length > 0 ? whereSql + " AND content_vector IS NOT NULL" : "WHERE content_vector IS NOT NULL")}
                ORDER BY content_vector::halfvec(3072) <=> @embedding::halfvec(3072)
                LIMIT @chunkLimit
            )
            SELECT DISTINCT evaluation_id
            FROM (SELECT evaluation_id FROM kw UNION ALL SELECT evaluation_id FROM vec) matches
            """;

        await using var cmd = _dataSource.CreateCommand(sql);
        cmd.Parameters.AddWithValue("query", query);
        cmd.Parameters.AddWithValue("embedding", new Vector(embedding));
        cmd.Parameters.AddWithValue("chunkLimit", chunkLimit);
        foreach (var p in parameters)
            cmd.Parameters.Add(p);

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            ids.Add(reader.GetString(0));

        _logger.LogInformation("Content search matched {Count} unique evaluations", ids.Count);
        return ids;
    }

    /// <summary>
    ///     Returns the distinct evaluation ids that have chunks matching the organizations
    ///     filter (case-insensitive), without any text query.
    /// </summary>
    public async Task<HashSet<string>> GetEvaluationIdsByOrganizationsAsync(
        string[] organizations,
        CancellationToken ct = default)
    {
        await using var cmd = _dataSource.CreateCommand($"""
            SELECT DISTINCT evaluation_id
            FROM {Table}
            WHERE EXISTS (SELECT 1 FROM unnest(organizations) org WHERE lower(org) = ANY(@orgs))
            """);
        cmd.Parameters.AddWithValue("orgs", organizations.Select(o => o.ToLowerInvariant()).ToArray());

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            ids.Add(reader.GetString(0));
        return ids;
    }

    private static (string filterSql, List<NpgsqlParameter> parameters) BuildFilterClause(
        string[]? organizations,
        string[]? evaluationIds,
        string[]? researchTypes,
        YearFilter? yearFilter)
    {
        var clauses = new List<string>();
        var parameters = new List<NpgsqlParameter>();

        if (organizations is { Length: > 0 })
        {
            clauses.Add("EXISTS (SELECT 1 FROM unnest(organizations) org WHERE lower(org) = ANY(@orgs))");
            parameters.Add(new NpgsqlParameter("orgs", organizations.Select(o => o.ToLowerInvariant()).ToArray()));
        }

        if (evaluationIds is { Length: > 0 })
        {
            clauses.Add("evaluation_id = ANY(@evaluationIds)");
            parameters.Add(new NpgsqlParameter("evaluationIds", evaluationIds));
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

        var filterSql = clauses.Count > 0 ? " AND " + string.Join(" AND ", clauses) : string.Empty;
        return (filterSql, parameters);
    }

    private static TextChunk ReadChunk(NpgsqlDataReader reader)
    {
        return new TextChunk
        {
            Id = reader.GetString(0),
            ChunkId = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
            EvaluationId = reader.GetString(2),
            EvaluationTitle = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
            ArtifactName = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
            SourceUrl = reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
            ArtifactUrl = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
            ChunkIndex = reader.GetInt32(7),
            ContentChunk = reader.GetString(8),
            PageNumbers = reader.GetFieldValue<int[]>(9),
            Section = reader.IsDBNull(10) ? null : reader.GetString(10),
            Heading = reader.IsDBNull(11) ? null : reader.GetString(11),
            SemanticRole = reader.IsDBNull(12) ? null : reader.GetString(12),
            Organizations = reader.GetFieldValue<string[]>(13).ToList(),
            Locations = reader.GetFieldValue<string[]>(14).ToList(),
            Persons = reader.GetFieldValue<string[]>(15).ToList(),
            Dates = reader.GetFieldValue<string[]>(16).ToList(),
            Status = reader.IsDBNull(17) ? null : reader.GetString(17),
            ResearchType = reader.IsDBNull(18) ? null : reader.GetString(18),
            CompletionYear = reader.IsDBNull(19) ? null : reader.GetInt32(19),
            Departments = reader.IsDBNull(20) ? null : reader.GetString(20),
            Chapter = reader.IsDBNull(21) ? null : reader.GetString(21),
            ParsedDocumentUrl = reader.IsDBNull(22) ? null : reader.GetString(22),
            Language = reader.IsDBNull(23) ? "nl" : reader.GetString(23),
            CompactElements = ParseSemanticElements(reader.GetFieldValue<string[]>(24))
        };
    }

    /// <summary>
    ///     Semantic elements are stored in their index form "role|type|page|preview"
    ///     (same encoding as TextChunk.ElementsForIndex).
    /// </summary>
    private static List<CompactSemanticElement> ParseSemanticElements(string[] elements)
    {
        var result = new List<CompactSemanticElement>(elements.Length);
        foreach (var element in elements)
        {
            var parts = element.Split('|', 4);
            if (parts.Length < 4)
                continue;
            result.Add(new CompactSemanticElement
            {
                Role = parts[0],
                ContentType = parts[1],
                PageNumber = int.TryParse(parts[2], out var page) ? page : 0,
                Content = parts[3]
            });
        }

        return result;
    }
}
