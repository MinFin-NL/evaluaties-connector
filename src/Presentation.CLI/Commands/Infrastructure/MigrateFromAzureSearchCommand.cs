using System.CommandLine;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using EvaluatiesConnector.Domain.Domain;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Infrastructure.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Infrastructure;

/// <summary>
///     One-off migration: exports both legacy Azure AI Search indexes (metadata + document
///     chunks, including their embeddings) and loads them into the PostgreSQL search tables.
///     This avoids re-parsing (Document Intelligence) and re-embedding (Azure OpenAI) costs.
///     Requires the old Azure Search environment to be reachable once; afterwards the
///     Azure:Search:* configuration can be dropped entirely.
/// </summary>
public static class MigrateFromAzureSearchCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("MigrateFromAzureSearchCommand");

        var endpointOption = new Option<string?>("--search-endpoint",
            "Azure AI Search endpoint (default: Azure:Search:Endpoint from configuration)");
        var apiKeyOption = new Option<string?>("--search-api-key",
            "Azure AI Search admin/query key (default: Azure:Search:ApiKey from configuration)");
        var evaluatiesIndexOption = new Option<string?>("--evaluaties-index",
            "Name of the legacy evaluaties (metadata) index (default: Azure:Search:EvaluatiesIndexName)");
        var documentsIndexOption = new Option<string?>("--documents-index",
            "Name of the legacy documents (chunks) index (default: Azure:Search:DocumentsIndexName)");

        var command = new Command("migrate-from-azure-search",
            "Migrate all data from the legacy Azure AI Search indexes into the PostgreSQL search tables");
        command.AddOption(endpointOption);
        command.AddOption(apiKeyOption);
        command.AddOption(evaluatiesIndexOption);
        command.AddOption(documentsIndexOption);

        command.SetHandler(async (endpoint, apiKey, evaluatiesIndex, documentsIndex) =>
        {
            try
            {
                endpoint ??= config["Azure:Search:Endpoint"];
                apiKey ??= config["Azure:Search:ApiKey"];
                evaluatiesIndex ??= config["Azure:Search:EvaluatiesIndexName"];
                documentsIndex ??= config["Azure:Search:DocumentsIndexName"];

                if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) ||
                    string.IsNullOrWhiteSpace(evaluatiesIndex) || string.IsNullOrWhiteSpace(documentsIndex))
                {
                    logger.LogError(
                        "Azure Search source not configured. Provide --search-endpoint, --search-api-key, " +
                        "--evaluaties-index and --documents-index (or the Azure:Search:* configuration values).");
                    Environment.Exit(1);
                    return;
                }

                var credential = new AzureKeyCredential(apiKey);
                var evaluatiesClient = new SearchClient(new Uri(endpoint), evaluatiesIndex, credential);
                var documentsClient = new SearchClient(new Uri(endpoint), documentsIndex, credential);

                await using var dataSource = PostgresDataSourceFactory.Create(config);
                var schemaManager = new PostgresSchemaManager(
                    dataSource, loggerFactory.CreateLogger<PostgresSchemaManager>());
                var metadataStore = new EvaluatieMetadataStore(
                    dataSource, loggerFactory.CreateLogger<EvaluatieMetadataStore>());
                var chunkStore = new DocumentChunkStore(
                    dataSource, loggerFactory.CreateLogger<DocumentChunkStore>());

                logger.LogInformation("Step 1/3: Ensuring PostgreSQL schema...");
                await schemaManager.EnsureSchemaAsync();

                logger.LogInformation("Step 2/3: Migrating evaluaties metadata from index {Index}...", evaluatiesIndex);
                var metadataCount = await MigrateEvaluatiesAsync(evaluatiesClient, metadataStore, logger);
                logger.LogInformation("✅ Migrated {Count} evaluaties", metadataCount);

                logger.LogInformation("Step 3/3: Migrating document chunks from index {Index}...", documentsIndex);
                var chunkCount = await MigrateDocumentChunksAsync(documentsClient, chunkStore, logger);
                logger.LogInformation("✅ Migrated {Count} document chunks", chunkCount);

                logger.LogInformation("🎉 Migration complete! evaluaties: {MetadataCount}, document_chunks: {ChunkCount}",
                    await metadataStore.GetCountAsync(), await chunkStore.GetCountAsync());
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Migration failed");
                Environment.Exit(1);
            }
        }, endpointOption, apiKeyOption, evaluatiesIndexOption, documentsIndexOption);

        return command;
    }

    private static async Task<int> MigrateEvaluatiesAsync(
        SearchClient evaluatiesClient,
        EvaluatieMetadataStore metadataStore,
        ILogger logger)
    {
        const int pageSize = 1000;
        var migrated = 0;

        for (var skip = 0;; skip += pageSize)
        {
            var options = new SearchOptions { Size = pageSize, Skip = skip };
            var response = await evaluatiesClient.SearchAsync<SearchDocument>("*", options);

            var pageCount = 0;
            await foreach (var result in response.Value.GetResultsAsync())
            {
                pageCount++;
                var doc = result.Document;

                var record = new EvaluatieRecord
                {
                    Metadata = new EvaluatieMetadata
                    {
                        Id = GetString(doc, "id"),
                        Title = GetString(doc, "title"),
                        Status = GetStringOrNull(doc, "status"),
                        ResearchType = GetStringOrNull(doc, "researchType"),
                        CompletionYear = GetInt(doc, "completionYear"),
                        Departments = GetStringOrNull(doc, "departments"),
                        Chapter = GetStringOrNull(doc, "chapter"),
                        SourceUrl = GetString(doc, "sourceUrl"),
                        AdditionalInfo = GetStringOrNull(doc, "additionalInfo"),
                        Artifacts = GetStringList(doc, "artifacts"),
                        ParsedDocumentUrls = GetStringList(doc, "parsedDocumentUrls"),
                        Language = GetStringOrNull(doc, "language") ?? "nl",
                        CrawledAt = GetDateTime(doc, "crawledAt"),
                        ParsedAt = GetDateTime(doc, "parsedAt")
                    },
                    ContentHash = GetStringOrNull(doc, "contentHash"),
                    ContentVector = GetFloatArray(doc, "contentVector"),
                    EmbeddingModel = GetStringOrNull(doc, "embeddingModel")
                };

                await metadataStore.UpsertAsync(record);
                migrated++;
            }

            logger.LogInformation("  Migrated {Total} evaluaties so far...", migrated);
            if (pageCount < pageSize)
                break;
        }

        return migrated;
    }

    private static async Task<int> MigrateDocumentChunksAsync(
        SearchClient documentsClient,
        DocumentChunkStore chunkStore,
        ILogger logger)
    {
        // Deep paging with skip is capped at 100k documents, so page per evaluation:
        // enumerate the distinct evaluationIds via a facet, then pull each evaluation's
        // chunks with a filter (each is far below the cap).
        var facetOptions = new SearchOptions { Size = 0 };
        facetOptions.Facets.Add("evaluationId,count:100000");
        var facetResponse = await documentsClient.SearchAsync<SearchDocument>("*", facetOptions);

        var evaluationIds = facetResponse.Value.Facets["evaluationId"]
            .Select(f => f.Value.ToString()!)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToList();

        logger.LogInformation("  Found {Count} evaluations with chunks", evaluationIds.Count);

        const int pageSize = 1000;
        var migrated = 0;
        var processedEvaluations = 0;

        foreach (var evaluationId in evaluationIds)
        {
            var chunks = new List<TextChunk>();

            for (var skip = 0;; skip += pageSize)
            {
                var options = new SearchOptions
                {
                    Size = pageSize,
                    Skip = skip,
                    Filter = $"evaluationId eq '{evaluationId.Replace("'", "''")}'"
                };

                var response = await documentsClient.SearchAsync<SearchDocument>("*", options);

                var pageCount = 0;
                await foreach (var result in response.Value.GetResultsAsync())
                {
                    pageCount++;
                    chunks.Add(MapChunk(result.Document));
                }

                if (pageCount < pageSize)
                    break;
            }

            if (chunks.Count > 0)
            {
                await chunkStore.UpsertChunksAsync(chunks);
                migrated += chunks.Count;
            }

            processedEvaluations++;
            if (processedEvaluations % 25 == 0 || processedEvaluations == evaluationIds.Count)
            {
                logger.LogInformation("  Progress: {Evaluations}/{Total} evaluations, {Chunks} chunks migrated",
                    processedEvaluations, evaluationIds.Count, migrated);
            }
        }

        return migrated;
    }

    private static TextChunk MapChunk(SearchDocument doc)
    {
        return new TextChunk
        {
            Id = GetString(doc, "id"),
            ChunkId = GetString(doc, "chunkId"),
            EvaluationId = GetString(doc, "evaluationId"),
            EvaluationTitle = GetString(doc, "evaluationTitle"),
            ArtifactName = GetString(doc, "artifactName"),
            SourceUrl = GetString(doc, "sourceUrl"),
            ArtifactUrl = GetString(doc, "artifactUrl"),
            ChunkIndex = GetInt(doc, "chunkIndex") ?? 0,
            ContentChunk = GetString(doc, "contentChunk"),
            ContentVector = GetFloatArray(doc, "contentVector"),
            EmbeddingModel = GetStringOrNull(doc, "embeddingModel"),
            EmbeddingDimensions = GetInt(doc, "embeddingDimensions"),
            PageNumbers = GetIntList(doc, "pageNumbers").ToArray(),
            Section = GetStringOrNull(doc, "section"),
            Heading = GetStringOrNull(doc, "heading"),
            SemanticRole = GetStringOrNull(doc, "semanticRole"),
            Organizations = GetStringList(doc, "organizations"),
            Locations = GetStringList(doc, "locations"),
            Persons = GetStringList(doc, "persons"),
            Dates = GetStringList(doc, "dates"),
            Status = GetStringOrNull(doc, "status"),
            ResearchType = GetStringOrNull(doc, "researchType"),
            CompletionYear = GetInt(doc, "completionYear"),
            Departments = GetStringOrNull(doc, "departments"),
            Chapter = GetStringOrNull(doc, "chapter"),
            ParsedDocumentUrl = GetStringOrNull(doc, "parsedDocumentUrl"),
            Language = GetStringOrNull(doc, "language") ?? "nl",
            EnrichedAt = GetDateTimeOffset(doc, "enrichedAt"),
            CompactElements = ParseSemanticElements(GetStringList(doc, "semanticElements"))
        };
    }

    /// <summary>
    ///     Semantic elements were indexed as "role|type|page|preview" strings
    ///     (TextChunk.ElementsForIndex); parse them back into compact elements.
    /// </summary>
    private static List<CompactSemanticElement> ParseSemanticElements(List<string> elements)
    {
        var result = new List<CompactSemanticElement>(elements.Count);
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

    private static string GetString(SearchDocument doc, string key)
    {
        return doc.TryGetValue(key, out var value) ? value?.ToString() ?? string.Empty : string.Empty;
    }

    private static string? GetStringOrNull(SearchDocument doc, string key)
    {
        var value = GetString(doc, key);
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static int? GetInt(SearchDocument doc, string key)
    {
        if (doc.TryGetValue(key, out var value) && value != null)
        {
            if (value is int i) return i;
            if (value is long l) return (int)l;
            if (int.TryParse(value.ToString(), out var parsed)) return parsed;
        }

        return null;
    }

    private static DateTime GetDateTime(SearchDocument doc, string key)
    {
        if (doc.TryGetValue(key, out var value))
        {
            if (value is DateTimeOffset dto) return dto.UtcDateTime;
            if (value is DateTime dt) return dt;
        }

        return default;
    }

    private static DateTimeOffset? GetDateTimeOffset(SearchDocument doc, string key)
    {
        if (doc.TryGetValue(key, out var value))
        {
            if (value is DateTimeOffset dto) return dto;
            if (value is DateTime dt) return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

        return null;
    }

    private static List<string> GetStringList(SearchDocument doc, string key)
    {
        var result = new List<string>();
        if (doc.TryGetValue(key, out var value) && value is System.Collections.IEnumerable enumerable and not string)
        {
            foreach (var item in enumerable)
            {
                var str = item?.ToString();
                if (!string.IsNullOrEmpty(str))
                    result.Add(str);
            }
        }

        return result;
    }

    private static List<int> GetIntList(SearchDocument doc, string key)
    {
        var result = new List<int>();
        if (doc.TryGetValue(key, out var value) && value is System.Collections.IEnumerable enumerable and not string)
        {
            foreach (var item in enumerable)
            {
                if (item is int i) result.Add(i);
                else if (item is long l) result.Add((int)l);
                else if (int.TryParse(item?.ToString(), out var parsed)) result.Add(parsed);
            }
        }

        return result;
    }

    private static float[]? GetFloatArray(SearchDocument doc, string key)
    {
        if (!doc.TryGetValue(key, out var value) || value is not System.Collections.IEnumerable enumerable || value is string)
            return null;

        var result = new List<float>();
        foreach (var item in enumerable)
        {
            switch (item)
            {
                case float f:
                    result.Add(f);
                    break;
                case double d:
                    result.Add((float)d);
                    break;
                default:
                    if (float.TryParse(item?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                        result.Add(parsed);
                    break;
            }
        }

        return result.Count > 0 ? result.ToArray() : null;
    }
}
