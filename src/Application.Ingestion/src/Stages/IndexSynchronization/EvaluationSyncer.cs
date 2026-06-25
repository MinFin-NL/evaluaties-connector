using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Utilities;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;

/// <summary>
///     Service for syncing evaluations to Azure AI Search.
///     Handles additions, updates, and deletions (hard delete).
/// </summary>
public class EvaluationSyncService
{
    private readonly EvaluationStorageService _storageService;
    private readonly IConfiguration _config;
    private readonly ILogger<EvaluationSyncService> _logger;
    private readonly SearchClient _documentsClient;
    private readonly SearchClient _evaluatiesClient;
    private readonly OpenAIEmbeddingService? _embeddingService;

    public EvaluationSyncService(
        EvaluationStorageService storageService,
        IConfiguration config,
        ILogger<EvaluationSyncService> logger,
        OpenAIEmbeddingService? embeddingService = null)
    {
        _storageService = storageService;
        _config = config;
        _logger = logger;
        _embeddingService = embeddingService;

        // Initialize Azure Search clients
        var searchEndpoint = config["Azure:Search:Endpoint"];
        var searchApiKey = config["Azure:Search:ApiKey"];
        var documentsIndexName = config["Azure:Search:DocumentsIndexName"];
        var evaluatiesIndexName = config["Azure:Search:EvaluatiesIndexName"];

        if (string.IsNullOrEmpty(searchEndpoint) || string.IsNullOrEmpty(searchApiKey) ||
            string.IsNullOrEmpty(documentsIndexName) || string.IsNullOrEmpty(evaluatiesIndexName))
        {
            throw new InvalidOperationException(
                "Azure Search not configured. Please set Azure:Search:Endpoint, ApiKey, DocumentsIndexName, and EvaluatiesIndexName");
        }

        var credential = new AzureKeyCredential(searchApiKey);
        _documentsClient = new SearchClient(new Uri(searchEndpoint), documentsIndexName, credential);
        _evaluatiesClient = new SearchClient(new Uri(searchEndpoint), evaluatiesIndexName, credential);
    }

    /// <summary>
    ///     Sync evaluations to Azure AI Search.
    ///     - Adds new evaluations
    ///     - Updates changed evaluations
    ///     - Deletes removed evaluations (hard delete - immediate)
    /// </summary>
    public async Task<SyncResult> SyncAsync(SyncOptions? options = null, CancellationToken ct = default)
    {
        options ??= new SyncOptions();

        _logger.LogInformation("Starting sync{Mode}...",
            options.ForceFull ? " (force-full)" : " (incremental)");

        var result = new SyncResult();

        // Load all states
        var evaluationIds = await _storageService.GetAllEvaluationIdsAsync(ct);
        var allStates = new List<IngestionState>();
        
        foreach (var evaluationId in evaluationIds)
        {
            var state = await _storageService.LoadMetadataAsync(evaluationId, ct);
            if (state != null)
            {
                allStates.Add(state);
            }
        }

        // Separate into: to-sync, to-delete
        // Re-sync when: never indexed, a full re-sync was requested, OR the metadata
        // was edited after it was last indexed (ParsedAt > IndexedAt). The last case
        // ensures metadata-only changes in Table Storage (e.g. backfilled chapter,
        // completionYear, status) actually propagate to the search index — previously
        // they were silently skipped because IndexedAt was already set.
        var toSync = allStates
            .Where(s => !s.DeletedAt.HasValue && (
                !s.IndexedAt.HasValue
                || options.ForceFull
                || (s.ParsedAt.HasValue && s.ParsedAt.Value > s.IndexedAt.Value)))
            .ToList();
        
        var toDelete = allStates
            .Where(s => s.DeletedAt.HasValue)
            .ToList();

        _logger.LogInformation("Found {Sync} to sync, {Delete} to delete",
            toSync.Count, toDelete.Count);

        // PHASE 1: Handle deletions (hard delete immediately)
        if (toDelete.Any())
        {
            _logger.LogInformation("Phase 1/2: Deleting {Count} evaluations...", toDelete.Count);
            
            foreach (var state in toDelete)
            {
                if (ct.IsCancellationRequested)
                {
                    _logger.LogWarning("Sync cancelled");
                    break;
                }

                try
                {
                    _logger.LogInformation("Deleting {EvalId}...", state.EvaluationId);

                    // Remove from search indexes
                    var deletedChunks = await DeleteAllChunksForEvaluationAsync(state.EvaluationId, ct);
                    result.TotalChunksDeleted += deletedChunks;
                    
                    await DeleteEvaluatieMetadataAsync(state.EvaluationId, ct);

                    // Remove from blob storage (all artifacts, chunks, parsed docs)
                    await _storageService.DeleteFolderAsync(state.EvaluationId, ct);

                    // Remove from Table Storage (hard delete - state only, discovery is now part of state)
                    await _storageService.DeleteMetadataAsync(state.EvaluationId, ct);

                    result.DeletedCount++;
                    _logger.LogInformation("✓ Deleted {EvalId} (complete hard delete)", state.EvaluationId);
                }
                catch (Exception ex)
                {
                    result.FailedCount++;
                    result.FailedEvaluationIds.Add(state.EvaluationId);
                    _logger.LogError(ex, "Failed to delete {EvalId}", state.EvaluationId);
                }
            }
        }

        // PHASE 2: Sync additions/updates
        if (toSync.Any())
        {
            _logger.LogInformation("Phase 2/2: Syncing {Count} evaluations...", toSync.Count);
            
            foreach (var state in toSync)
            {
                if (ct.IsCancellationRequested)
                {
                    _logger.LogWarning("Sync cancelled");
                    break;
                }

                try
                {
                    var isNew = !state.IndexedAt.HasValue;
                    
                    // Validate that all upstream stages are complete before indexing
                    if (!state.IngestedAt.HasValue ||
                        !state.ExtractedAt.HasValue ||
                        !state.GeneratedAt.HasValue)
                    {
                        _logger.LogWarning("Skipping {EvalId} - upstream processing incomplete (Ingested: {Ingested}, Extracted: {Extracted}, Generated: {Generated})",
                            state.EvaluationId, 
                            state.IngestedAt?.ToString() ?? "null",
                            state.ExtractedAt?.ToString() ?? "null", 
                            state.GeneratedAt?.ToString() ?? "null");
                        result.FailedCount++;
                        result.FailedEvaluationIds.Add(state.EvaluationId);
                        continue;
                    }
                    
                    _logger.LogInformation("{Action} {EvalId}...",
                        isNew ? "Adding" : "Updating", state.EvaluationId);

                    // Delete-then-insert strategy (handles updates)
                    var deletedChunks = await DeleteAllChunksForEvaluationAsync(state.EvaluationId, ct);
                    result.TotalChunksDeleted += deletedChunks;

                    await DeleteEvaluatieMetadataAsync(state.EvaluationId, ct);

                    // Index new data
                    int indexedChunks = 0;
                    if (state.ArtifactIds.Any())
                    {
                        indexedChunks = await IndexChunksForEvaluationAsync(state, ct);
                        result.TotalChunksIndexed += indexedChunks;
                    }
                    else
                    {
                        _logger.LogDebug("No artifacts for {EvalId}, skipping chunk indexing", state.EvaluationId);
                    }

                    await IndexEvaluatieMetadataAsync(state, ct);

                    // Update state ONLY after successful indexing
                    state.IndexedAt = DateTime.UtcNow;
                    await _storageService.SaveMetadataAsync(state, ct);

                    if (isNew)
                        result.AddedCount++;
                    else
                        result.UpdatedCount++;

                    _logger.LogInformation("✓ {Action} {EvalId} ({Chunks} chunks)",
                        isNew ? "Added" : "Updated", state.EvaluationId, indexedChunks);
                }
                catch (Exception ex)
                {
                    result.FailedCount++;
                    result.FailedEvaluationIds.Add(state.EvaluationId);
                    _logger.LogError(ex, "Failed to sync {EvalId}", state.EvaluationId);
                }
            }
        }

        _logger.LogInformation(
            "✓ Sync complete! Added: {Added}, Updated: {Updated}, Deleted: {Deleted}, Failed: {Failed}",
            result.AddedCount, result.UpdatedCount, result.DeletedCount, result.FailedCount);

        return result;
    }

    /// <summary>
    ///     Delete all document chunks for an evaluation from the documents index.
    /// </summary>
    private async Task<int> DeleteAllChunksForEvaluationAsync(string evaluationId, CancellationToken ct)
    {
        _logger.LogDebug("Deleting existing chunks for {EvalId}...", evaluationId);

        var filter = $"evaluationId eq '{evaluationId}'";
        var searchOptions = new SearchOptions
        {
            Filter = filter,
            Select = { "id" },
            Size = 1000
        };

        var results = await _documentsClient.SearchAsync<SearchDocument>("*", searchOptions, ct);
        var chunkIds = new List<string>();

        await foreach (var result in results.Value.GetResultsAsync())
        {
            if (result.Document.TryGetValue("id", out var id))
            {
                chunkIds.Add(id.ToString()!);
            }
        }

        if (chunkIds.Any())
        {
            var batch = IndexDocumentsBatch.Delete("id", chunkIds);
            await _documentsClient.IndexDocumentsAsync(batch, cancellationToken: ct);
            _logger.LogInformation("Deleted {Count} existing chunks for {EvalId}",
                chunkIds.Count, evaluationId);
            return chunkIds.Count;
        }

        _logger.LogDebug("No existing chunks found for {EvalId}", evaluationId);
        return 0;
    }

    /// <summary>
    ///     Delete evaluation metadata from the evaluaties index.
    /// </summary>
    private async Task DeleteEvaluatieMetadataAsync(string evaluationId, CancellationToken ct)
    {
        _logger.LogDebug("Deleting existing metadata for {EvalId}...", evaluationId);

        try
        {
            var batch = IndexDocumentsBatch.Delete("id", new[] { evaluationId });
            await _evaluatiesClient.IndexDocumentsAsync(batch, cancellationToken: ct);
            _logger.LogDebug("Deleted metadata for {EvalId}", evaluationId);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Metadata doesn't exist yet - this is fine
            _logger.LogDebug("No existing metadata found for {EvalId}", evaluationId);
        }
    }

    /// <summary>
    ///     Index all chunks for an evaluation's artifacts.
    /// </summary>
    private async Task<int> IndexChunksForEvaluationAsync(IngestionState state, CancellationToken ct)
    {
        var allChunks = new List<TextChunk>();

        foreach (var artifactName in state.ArtifactNames)
        {
            var chunksPath = EvaluationPathUtility.GetChunksPath(state.EvaluationId, artifactName);

            try
            {
                var chunks = await _storageService.LoadJsonAsync<TextChunk[]>(chunksPath, ct);
                if (chunks != null && chunks.Length > 0)
                {
                    allChunks.AddRange(chunks);
                    _logger.LogDebug("Loaded {Count} chunks from {ArtifactName}",
                        chunks.Length, artifactName);
                }
                else
                {
                    _logger.LogWarning("No chunks found in {Path}", chunksPath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load chunks from {Path}", chunksPath);
                // Continue with other artifacts
            }
        }

        if (allChunks.Any())
        {
            // Prepare chunks for indexing by converting CompactElements to string arrays
            var indexableChunks = allChunks.Select(chunk => new
            {
                id = chunk.Id,
                chunkId = chunk.ChunkId,
                title = chunk.EvaluationTitle,
                evaluationId = chunk.EvaluationId,
                artifactName = chunk.ArtifactName,
                sourceUrl = chunk.SourceUrl,
                artifactUrl = chunk.ArtifactUrl,
                chunkIndex = chunk.ChunkIndex,
                contentChunk = chunk.ContentChunk,
                contentVector = chunk.ContentVector,
                embeddingModel = chunk.EmbeddingModel,
                embeddingDimensions = chunk.EmbeddingDimensions,
                pageNumbers = chunk.PageNumbers,
                section = chunk.Section,
                heading = chunk.Heading,
                semanticRole = chunk.SemanticRole,
                organizations = chunk.Organizations.ToArray(),
                locations = chunk.Locations.ToArray(),
                persons = chunk.Persons.ToArray(),
                dates = chunk.Dates.ToArray(),
                evaluationTitle = chunk.EvaluationTitle,
                status = chunk.Status,
                researchType = chunk.ResearchType,
                completionYear = chunk.CompletionYear,
                departments = chunk.Departments,
                chapter = chunk.Chapter,
                parsedDocumentUrl = chunk.ParsedDocumentUrl,
                language = chunk.Language,
                semanticElements = chunk.ElementsForIndex.ToArray(),
                enrichedAt = chunk.EnrichedAt,
                indexedAt = chunk.IndexedAt ?? DateTimeOffset.UtcNow
            }).ToList();

            var batch = IndexDocumentsBatch.Upload(indexableChunks);
            await _documentsClient.IndexDocumentsAsync(batch, cancellationToken: ct);
            _logger.LogDebug("Indexed {Count} chunks for {EvalId}",
                allChunks.Count, state.EvaluationId);
            return allChunks.Count;
        }

        return 0;
    }

    /// <summary>
    ///     Index evaluation metadata to the evaluaties index.
    /// </summary>
    private async Task IndexEvaluatieMetadataAsync(IngestionState state, CancellationToken ct)
    {
        // Discovery metadata is now part of state - no need to load separately

        // Use artifact names from state (stored during discovery)
        var artifactNames = state.ArtifactNames.Count > 0 
            ? state.ArtifactNames 
            : new List<string>();
        
        _logger.LogInformation("Using {Count} artifact names from state for {EvalId}", 
            artifactNames.Count, state.EvaluationId);
        
        // Load all chunks to extract parsedDocumentUrls
        var parsedDocumentUrls = new List<string>();
        _logger.LogInformation("Extracting analyzed document URLs from {ArtifactCount} artifacts for {EvalId}", 
            state.ArtifactNames.Count, state.EvaluationId);
        
        foreach (var artifactName in state.ArtifactNames)
        {
            var chunksPath = EvaluationPathUtility.GetChunksPath(state.EvaluationId, artifactName);

            try
            {
                var chunks = await _storageService.LoadJsonAsync<TextChunk[]>(chunksPath, ct);
                if (chunks != null && chunks.Length > 0)
                {
                    // Get first chunk's URL (all chunks from same artifact have same URL)
                    var url = chunks[0].ParsedDocumentUrl;
                    _logger.LogInformation("  Artifact {ArtifactName}: URL = {Url}", artifactName, url ?? "(null)");
                    if (!string.IsNullOrEmpty(url) && !parsedDocumentUrls.Contains(url))
                    {
                        parsedDocumentUrls.Add(url);
                    }
                }
                else
                {
                    _logger.LogWarning("  Artifact {ArtifactName}: No chunks found", artifactName);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not load chunks from {Path} to extract URL", chunksPath);
            }
        }

        // Build metadata document
        var metadataDoc = new SearchDocument
        {
            ["id"] = state.EvaluationId,
            ["title"] = state.Title ?? state.EvaluationId,
            ["status"] = state.Status,
            ["researchType"] = state.ResearchType,
            ["completionYear"] = state.CompletionYear,
            ["departments"] = state.Departments,
            ["chapter"] = state.Chapter,
            ["contentHash"] = state.ContentHash,
            ["sourceUrl"] = state.SourceUrl,
            ["additionalInfo"] = state.AdditionalInfo,
            ["crawledAt"] = state.CrawledAt ?? DateTime.UtcNow,
            ["parsedAt"] = state.ParsedAt ?? DateTime.UtcNow,
            ["artifacts"] = artifactNames.ToArray(),
            ["parsedDocumentUrls"] = parsedDocumentUrls.ToArray(),
            ["language"] = state.Language ?? "nl",
            ["indexedAt"] = DateTimeOffset.UtcNow
        };

        // Generate the metadata embedding so semantic discovery on the evaluaties index works.
        // Without this the contentVector field stays empty and any conceptual query whose literal
        // token isn't in the title/additionalInfo returns nothing from the metadata index.
        if (_embeddingService != null &&
            (!string.IsNullOrWhiteSpace(state.Title) || !string.IsNullOrWhiteSpace(state.AdditionalInfo)))
        {
            try
            {
                var textToEmbed = string.IsNullOrWhiteSpace(state.AdditionalInfo)
                    ? state.Title
                    : $"{state.Title}\n\n{state.AdditionalInfo}";

                var embedding = await _embeddingService.GenerateEmbeddingAsync(textToEmbed!, ct);
                metadataDoc["contentVector"] = embedding;
                metadataDoc["embeddingModel"] = _embeddingService.GetModelName();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to generate metadata embedding for {EvalId} - indexing without vector", state.EvaluationId);
            }
        }

        var batch = IndexDocumentsBatch.Upload(new[] { metadataDoc });
        await _evaluatiesClient.IndexDocumentsAsync(batch, cancellationToken: ct);
        _logger.LogInformation("Indexed metadata for {EvalId} with {UrlCount} analyzed document URLs",
            state.EvaluationId, parsedDocumentUrls.Count);
    }
}
