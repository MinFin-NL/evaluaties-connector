using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Postgres;

/// <summary>
///     Validates PostgreSQL connectivity at application startup and ensures the search
///     schema (evaluaties + document_chunks tables) exists, mirroring how the former
///     Azure AI Search validation auto-created missing indexes.
/// </summary>
public static class PostgresStartupValidator
{
    public static async Task ValidateAsync(
        IConfiguration configuration,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken = default)
    {
        var logger = loggerFactory.CreateLogger(typeof(PostgresStartupValidator));

        try
        {
            await using var dataSource = PostgresDataSourceFactory.Create(configuration);

            var schemaManager = new PostgresSchemaManager(
                dataSource, loggerFactory.CreateLogger<PostgresSchemaManager>());
            await schemaManager.EnsureSchemaAsync(cancellationToken);

            var evaluatieStore = new EvaluatieMetadataStore(
                dataSource, loggerFactory.CreateLogger<EvaluatieMetadataStore>());
            var chunkStore = new DocumentChunkStore(
                dataSource, loggerFactory.CreateLogger<DocumentChunkStore>());

            var evaluatieCount = await evaluatieStore.GetCountAsync(cancellationToken);
            var chunkCount = await chunkStore.GetCountAsync(cancellationToken);

            logger.LogInformation(
                "✓ PostgreSQL: Connected ({EvaluatieCount} evaluaties, {ChunkCount} document chunks)",
                evaluatieCount, chunkCount);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "✗ PostgreSQL: Failed");
            throw new InvalidOperationException("PostgreSQL is not accessible", ex);
        }
    }
}
