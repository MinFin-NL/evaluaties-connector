using Microsoft.Extensions.Logging;
using Npgsql;

namespace EvaluatiesConnector.Infrastructure.Postgres;

/// <summary>
///     Manages the PostgreSQL search schema: the evaluaties (metadata) and document_chunks
///     (content) tables that replace the former Azure AI Search indexes.
///     Requires the pgvector extension (>= 0.7 for halfvec, needed because
///     text-embedding-3-large vectors are 3072-dimensional - above the 2000-dim limit
///     for indexes on the plain vector type).
/// </summary>
public class PostgresSchemaManager
{
    public const string EvaluatiesTable = "evaluaties";
    public const string DocumentChunksTable = "document_chunks";

    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger<PostgresSchemaManager> _logger;

    public PostgresSchemaManager(NpgsqlDataSource dataSource, ILogger<PostgresSchemaManager> logger)
    {
        _dataSource = dataSource;
        _logger = logger;
    }

    private const string CreateEvaluatiesTableSql = $"""
        CREATE TABLE IF NOT EXISTS {EvaluatiesTable} (
            id                   text PRIMARY KEY,
            title                text NOT NULL DEFAULT '',
            additional_info      text,
            source_url           text,
            content_hash         text,
            status               text,
            research_type        text,
            completion_year      integer,
            departments          text,
            chapter              text,
            language             text NOT NULL DEFAULT 'nl',
            crawled_at           timestamptz,
            parsed_at            timestamptz,
            artifacts            text[] NOT NULL DEFAULT ARRAY[]::text[],
            parsed_document_urls text[] NOT NULL DEFAULT ARRAY[]::text[],
            content_vector       vector(3072),
            embedding_model      text,
            indexed_at           timestamptz,
            fts tsvector GENERATED ALWAYS AS (
                to_tsvector('dutch',
                    coalesce(title, '') || ' ' || coalesce(additional_info, '') || ' ' ||
                    coalesce(departments, '') || ' ' || coalesce(chapter, ''))
            ) STORED
        );
        CREATE INDEX IF NOT EXISTS idx_{EvaluatiesTable}_fts ON {EvaluatiesTable} USING gin (fts);
        CREATE INDEX IF NOT EXISTS idx_{EvaluatiesTable}_year ON {EvaluatiesTable} (completion_year);
        """;

    private const string CreateDocumentChunksTableSql = $"""
        CREATE TABLE IF NOT EXISTS {DocumentChunksTable} (
            id                   text PRIMARY KEY,
            chunk_id             text,
            evaluation_id        text NOT NULL,
            evaluation_title     text,
            artifact_name        text,
            source_url           text,
            artifact_url         text,
            chunk_index          integer NOT NULL DEFAULT 0,
            content_chunk        text NOT NULL DEFAULT '',
            content_vector       vector(3072),
            embedding_model      text,
            embedding_dimensions integer,
            page_numbers         integer[] NOT NULL DEFAULT ARRAY[]::integer[],
            section              text,
            heading              text,
            semantic_role        text,
            organizations        text[] NOT NULL DEFAULT ARRAY[]::text[],
            locations            text[] NOT NULL DEFAULT ARRAY[]::text[],
            persons              text[] NOT NULL DEFAULT ARRAY[]::text[],
            dates                text[] NOT NULL DEFAULT ARRAY[]::text[],
            status               text,
            research_type        text,
            completion_year      integer,
            departments          text,
            chapter              text,
            parsed_document_url  text,
            language             text NOT NULL DEFAULT 'nl',
            semantic_elements    text[] NOT NULL DEFAULT ARRAY[]::text[],
            enriched_at          timestamptz,
            indexed_at           timestamptz,
            fts tsvector GENERATED ALWAYS AS (
                to_tsvector('dutch',
                    coalesce(content_chunk, '') || ' ' || coalesce(heading, '') || ' ' ||
                    coalesce(section, '') || ' ' || coalesce(evaluation_title, ''))
            ) STORED
        );
        CREATE INDEX IF NOT EXISTS idx_{DocumentChunksTable}_fts ON {DocumentChunksTable} USING gin (fts);
        CREATE INDEX IF NOT EXISTS idx_{DocumentChunksTable}_evaluation ON {DocumentChunksTable} (evaluation_id);
        CREATE INDEX IF NOT EXISTS idx_{DocumentChunksTable}_orgs ON {DocumentChunksTable} USING gin (organizations);
        """;

    // 3072 dims exceed the 2000-dim limit for vector indexes, so the ANN index is built
    // on a halfvec cast. Queries must use the same expression to hit this index.
    private const string CreateChunkVectorIndexSql = $"""
        CREATE INDEX IF NOT EXISTS idx_{DocumentChunksTable}_vector
        ON {DocumentChunksTable}
        USING hnsw ((content_vector::halfvec(3072)) halfvec_cosine_ops)
        """;

    /// <summary>
    ///     Creates the pgvector extension and both tables when they don't exist yet.
    ///     Safe to call at every startup.
    /// </summary>
    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await ExecuteAsync("CREATE EXTENSION IF NOT EXISTS vector", ct);
        await ExecuteAsync(CreateEvaluatiesTableSql, ct);
        await ExecuteAsync(CreateDocumentChunksTableSql, ct);
        await CreateChunkVectorIndexAsync(ct);
        _logger.LogInformation("PostgreSQL schema ensured (tables: {Evaluaties}, {Chunks})",
            EvaluatiesTable, DocumentChunksTable);
    }

    /// <summary>
    ///     Create or recreate the evaluaties (metadata) table.
    /// </summary>
    public async Task<bool> CreateEvaluatiesTableAsync(bool forceRecreate = false, CancellationToken ct = default)
    {
        try
        {
            await ExecuteAsync("CREATE EXTENSION IF NOT EXISTS vector", ct);
            if (forceRecreate)
            {
                _logger.LogWarning("Force recreate requested - dropping table {Table}", EvaluatiesTable);
                await ExecuteAsync($"DROP TABLE IF EXISTS {EvaluatiesTable}", ct);
            }

            await ExecuteAsync(CreateEvaluatiesTableSql, ct);
            _logger.LogInformation("Created or updated table {Table}", EvaluatiesTable);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating table {Table}", EvaluatiesTable);
            return false;
        }
    }

    /// <summary>
    ///     Create or recreate the document_chunks (content) table.
    /// </summary>
    public async Task<bool> CreateDocumentChunksTableAsync(bool forceRecreate = false, CancellationToken ct = default)
    {
        try
        {
            await ExecuteAsync("CREATE EXTENSION IF NOT EXISTS vector", ct);
            if (forceRecreate)
            {
                _logger.LogWarning("Force recreate requested - dropping table {Table}", DocumentChunksTable);
                await ExecuteAsync($"DROP TABLE IF EXISTS {DocumentChunksTable}", ct);
            }

            await ExecuteAsync(CreateDocumentChunksTableSql, ct);
            await CreateChunkVectorIndexAsync(ct);
            _logger.LogInformation("Created or updated table {Table}", DocumentChunksTable);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating table {Table}", DocumentChunksTable);
            return false;
        }
    }

    private async Task CreateChunkVectorIndexAsync(CancellationToken ct)
    {
        try
        {
            await ExecuteAsync(CreateChunkVectorIndexSql, ct);
        }
        catch (PostgresException ex)
        {
            // Vector search still works without the ANN index (exact scan), so don't fail
            // startup on e.g. maintenance_work_mem limits - but surface the reason.
            _logger.LogWarning(ex,
                "Could not create HNSW vector index on {Table} - vector search falls back to exact scan. " +
                "Note: pgvector >= 0.7 (halfvec) is required for 3072-dim queries.",
                DocumentChunksTable);
        }
    }

    private async Task ExecuteAsync(string sql, CancellationToken ct)
    {
        await using var cmd = _dataSource.CreateCommand(sql);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
