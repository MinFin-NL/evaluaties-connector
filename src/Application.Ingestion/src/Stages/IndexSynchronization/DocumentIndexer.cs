using System.Text.Json;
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
///     Service for indexing document chunks to Azure AI Search.
///     Loads chunks with embeddings from the file system and uploads them to the search index.
/// </summary>
public class DocumentIndexingService
{
    private readonly EvaluationStorageService _storageService;
    private readonly IConfiguration _config;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILogger<DocumentIndexingService> _logger;

    public DocumentIndexingService(EvaluationStorageService storageService, IConfiguration config, ILogger<DocumentIndexingService> logger)
    {
        _storageService = storageService;
        _config = config;
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    /// <summary>
    ///     Index all document chunks with embeddings to Azure AI Search.
    ///     Uses streaming approach to process chunks in batches, minimizing memory usage.
    /// </summary>
    public async Task<IndexingResult> IndexAsync(IndexingOptions? options = null, CancellationToken ct = default)
    {
        options ??= new IndexingOptions();

        _logger.LogInformation("Starting document indexing to Azure AI Search...");

        // Get Azure Search configuration
        var searchEndpoint = _config["Azure:Search:Endpoint"];
        var searchApiKey = _config["Azure:Search:ApiKey"];
        var indexName = _config["Azure:Search:DocumentsIndexName"];

        if (string.IsNullOrEmpty(searchEndpoint) || string.IsNullOrEmpty(searchApiKey) ||
            string.IsNullOrEmpty(indexName))
            throw new InvalidOperationException(
                "Azure Search not configured. Please set Azure:Search:Endpoint, Azure:Search:ApiKey, and Azure:Search:DocumentsIndexName in appsettings.json");

        var searchLogger = new LoggerFactory().CreateLogger<SearchIndexService>();
        var searchService = new SearchIndexService(_config, indexName, searchLogger);

        // Process chunks in streaming batches to minimize memory usage
        var result = await ProcessChunksInBatchesAsync(options.DocumentsPath, options.BatchSize, searchService, ct);

        if (result.TotalDocumentsProcessed == 0)
        {
            _logger.LogWarning("No chunks found to index");
            _logger.LogWarning(
                "Make sure you've run: parse-documents, extract-entities, and generate-embeddings commands");
            return result;
        }

        var docCount = await searchService.GetDocumentCountAsync();
        _logger.LogInformation("Indexing complete");
        _logger.LogInformation("Total documents in index: {Count}", docCount);

        return result;
    }

    /// <summary>
    ///     Process and upload chunks in batches to minimize memory usage.
    ///     Streams through evaluations and uploads incrementally.
    /// </summary>
    private async Task<IndexingResult> ProcessChunksInBatchesAsync(
        string basePath, 
        int batchSize, 
        SearchIndexService searchService, 
        CancellationToken ct)
    {
        // Get all evaluation IDs from Table Storage
        _logger.LogInformation("Loading evaluation IDs from Table Storage...");
        var evaluationIdsList = await _storageService.GetAllEvaluationIdsAsync(ct);
        var evaluationIds = evaluationIdsList.ToArray();
        
        _logger.LogInformation("Found {Count} evaluations to process", evaluationIds.Length);

        var totalProcessed = 0;
        var totalSucceeded = 0;
        var totalFailed = 0;
        var currentBatch = new List<TextChunk>();

        for (var i = 0; i < evaluationIds.Length; i++)
        {
            if (ct.IsCancellationRequested)
            {
                _logger.LogWarning("Indexing cancelled by user");
                break;
            }

            var evaluationId = evaluationIds[i];

            // Load state to get artifact IDs
            var state = await _storageService.LoadMetadataAsync(evaluationId, ct);
            if (state == null || !state.ArtifactNames.Any())
            {
                _logger.LogDebug("Skipping {EvaluationId} - no state or artifacts", evaluationId);
                continue;
            }

            foreach (var artifactName in state.ArtifactNames)
            {
                var chunkFile = EvaluationPathUtility.GetChunksPath(evaluationId, artifactName);
                try
                {
                    var chunks = await _storageService.LoadJsonAsync<List<TextChunk>>(chunkFile, ct);

                    if (chunks != null && chunks.Count > 0)
                    {
                        currentBatch.AddRange(chunks);
                        totalProcessed += chunks.Count;
                        _logger.LogDebug("Loaded {Count} chunks from {EvaluationId}/{ArtifactName}",
                            chunks.Count, evaluationId, artifactName);

                        // Upload batch when it reaches the configured size
                        if (currentBatch.Count >= batchSize)
                        {
                            var uploadedCount = await UploadBatchAsync(searchService, currentBatch, ct);
                            totalSucceeded += uploadedCount;
                            totalFailed += currentBatch.Count - uploadedCount;
                            currentBatch.Clear();
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to load chunks from {ChunkFile}", chunkFile);
                    totalFailed++;
                }
            }

            // Log progress every 10 evaluations or at the end
            if ((i + 1) % 10 == 0 || i == evaluationIds.Length - 1)
            {
                _logger.LogInformation(
                    "Progress: {Current}/{Total} evaluations processed, {TotalChunks} chunks indexed",
                    i + 1, evaluationIds.Length, totalSucceeded);
            }
        }

        // Upload any remaining chunks in the final batch
        if (currentBatch.Count > 0)
        {
            var uploadedCount = await UploadBatchAsync(searchService, currentBatch, ct);
            totalSucceeded += uploadedCount;
            totalFailed += currentBatch.Count - uploadedCount;
            currentBatch.Clear();
        }

        _logger.LogInformation("Indexing summary: {Total} chunks processed, {Succeeded} succeeded, {Failed} failed",
            totalProcessed, totalSucceeded, totalFailed);

        return new IndexingResult
        {
            TotalDocumentsProcessed = totalProcessed,
            SuccessfullyIndexed = totalSucceeded,
            Failed = totalFailed
        };
    }

    /// <summary>
    ///     Upload a batch of chunks to Azure Search.
    /// </summary>
    private async Task<int> UploadBatchAsync(
        SearchIndexService searchService, 
        List<TextChunk> chunks, 
        CancellationToken ct)
    {
        try
        {
            await searchService.IndexDocumentsAsync(chunks);
            _logger.LogInformation("Uploaded batch of {Count} chunks to Azure Search", chunks.Count);
            return chunks.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload batch of {Count} chunks", chunks.Count);
            return 0;
        }
    }
}

/// <summary>
///     Result of an indexing operation.
/// </summary>
public class IndexingResult
{
    public int TotalDocumentsProcessed { get; set; }
    public int SuccessfullyIndexed { get; set; }
    public int Failed { get; set; }
}