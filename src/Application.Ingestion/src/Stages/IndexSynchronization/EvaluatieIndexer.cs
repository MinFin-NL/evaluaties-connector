using System.Text.Json;
using Azure;
using Azure.Search.Documents;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SearchDocument = Azure.Search.Documents.Models.SearchDocument;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;

/// <summary>
///     Service for indexing evaluaties metadata to Azure AI Search.
///     Loads metadata JSON files, optionally generates embeddings, and uploads to the search index.
/// </summary>
public class EvaluationIndexingService
{
    private readonly EvaluationStorageService _storageService;
    private readonly IConfiguration _config;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILogger<EvaluationIndexingService> _logger;

    public EvaluationIndexingService(EvaluationStorageService storageService, IConfiguration config, ILogger<EvaluationIndexingService> logger)
    {
        _storageService = storageService;
        _config = config;
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };
    }

    /// <summary>
    ///     Index all evaluaties metadata to Azure AI Search.
    /// </summary>
    public async Task<IndexingResult> IndexAsync(IndexingOptions? options = null, CancellationToken ct = default)
    {
        options ??= new IndexingOptions();

        _logger.LogInformation("Starting evaluaties metadata indexing...");
        _logger.LogInformation("Using documents path: {DocumentsPath}", options.DocumentsPath);

        // Get Azure Search configuration
        var searchEndpoint = _config["Azure:Search:Endpoint"];
        var searchApiKey = _config["Azure:Search:ApiKey"];
        var indexName = _config["Azure:Search:EvaluatiesIndexName"];

        if (string.IsNullOrEmpty(searchEndpoint) || string.IsNullOrEmpty(searchApiKey) ||
            string.IsNullOrEmpty(indexName))
            throw new InvalidOperationException(
                "Azure Search not configured. Please set Azure:Search:Endpoint, Azure:Search:ApiKey, and Azure:Search:EvaluatiesIndexName in appsettings.json");

        // Get all evaluation IDs from Table Storage
        _logger.LogInformation("Loading evaluation IDs from Table Storage...");
        var evaluationIds = await _storageService.GetAllEvaluationIdsAsync(ct);
        _logger.LogInformation("Found {Count} evaluations to index", evaluationIds.Count);

        if (evaluationIds.Count == 0)
        {
            _logger.LogWarning("No evaluations found to index");
            return new IndexingResult
            {
                TotalDocumentsProcessed = 0,
                SuccessfullyIndexed = 0,
                Failed = 0
            };
        }

        // Initialize embedding service if configured
        OpenAIEmbeddingService? embeddingService = null;
        // Canonical config key used everywhere else is EmbeddingDeploymentName; the old
        // "EmbeddingModel" key was never set, so this path silently skipped embeddings.
        var embeddingModel = _config["Azure:OpenAI:EmbeddingDeploymentName"];

        var openAIEndpoint = _config["Azure:OpenAI:Endpoint"];
        var openAIApiKey = _config["Azure:OpenAI:ApiKey"];

        if (!string.IsNullOrEmpty(openAIEndpoint) && !string.IsNullOrEmpty(openAIApiKey) &&
            !string.IsNullOrEmpty(embeddingModel))
        {
            embeddingService = new OpenAIEmbeddingService(openAIEndpoint, openAIApiKey, embeddingModel);
            _logger.LogInformation("Embedding service initialized - will generate embeddings for metadata");
        }
        else
        {
            _logger.LogInformation("Embedding service not configured - indexing without embeddings");
        }

        // Process metadata files
        var documentsToIndex = new List<SearchDocument>();
        var processedCount = 0;
        var failedCount = 0;

        foreach (var evaluationId in evaluationIds)
        {
            if (ct.IsCancellationRequested)
                break;

            try
            {
                _logger.LogInformation("Processing evaluation: {EvaluationId}", evaluationId);

                var document = await ProcessEvaluationMetadataAsync(evaluationId, embeddingService, embeddingModel, ct);
                if (document != null)
                {
                    documentsToIndex.Add(document);
                    processedCount++;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing evaluation: {EvaluationId}", evaluationId);
                failedCount++;

                if (!options.ContinueOnError)
                    throw;
            }
        }

        // Upload to Azure Search
        var uploadedCount = 0;

        if (documentsToIndex.Count > 0)
        {
            _logger.LogInformation("Uploading {Count} documents to index", documentsToIndex.Count);

            var searchClient =
                new SearchClient(new Uri(searchEndpoint), indexName, new AzureKeyCredential(searchApiKey));
            var uploadResult = await searchClient.UploadDocumentsAsync(documentsToIndex, cancellationToken: ct);

            uploadedCount = uploadResult.Value.Results.Count(r => r.Succeeded);
            _logger.LogInformation("Successfully indexed {Count} documents", uploadedCount);

            var uploadFailed = uploadResult.Value.Results.Where(r => !r.Succeeded).ToList();
            if (uploadFailed.Any())
            {
                _logger.LogWarning("Failed to upload {Count} documents", uploadFailed.Count);
                foreach (var failure in uploadFailed)
                    _logger.LogWarning("Failed: {Key} - {ErrorMessage}", failure.Key, failure.ErrorMessage);
                failedCount += uploadFailed.Count;
            }
        }

        _logger.LogInformation("Evaluaties metadata indexing complete");

        return new IndexingResult
        {
            TotalDocumentsProcessed = processedCount,
            SuccessfullyIndexed = uploadedCount,
            Failed = failedCount
        };
    }

    /// <summary>
    ///     Sanitize document ID to comply with Azure Search requirements.
    ///     Keys can only contain letters, digits, underscore (_), dash (-), or equal sign (=).
    /// </summary>
    private static string SanitizeDocumentId(string id)
    {
        // Decode URL encoding first (e.g., %20 -> space, %02 -> control char)
        id = Uri.UnescapeDataString(id);
        
        // Replace invalid characters with dash
        id = System.Text.RegularExpressions.Regex.Replace(id, @"[^a-zA-Z0-9_\-=]", "-");
        
        // Remove consecutive dashes
        id = System.Text.RegularExpressions.Regex.Replace(id, @"-+", "-");
        
        // Trim dashes from start/end
        id = id.Trim('-');
        
        return string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString() : id;
    }

    private async Task<SearchDocument?> ProcessEvaluationMetadataAsync(
        string evaluationId,
        OpenAIEmbeddingService? embeddingService,
        string? embeddingModel,
        CancellationToken ct)
    {
        // Load state - discovery metadata is now part of state
        var state = await _storageService.LoadMetadataAsync(evaluationId, ct);

        if (state == null)
        {
            _logger.LogWarning("No state found for evaluation: {EvaluationId}", evaluationId);
            return null;
        }

        // Sanitize the ID to ensure it's valid for Azure Search
        var sanitizedId = SanitizeDocumentId(state.EvaluationId);
        if (sanitizedId != state.EvaluationId)
        {
            _logger.LogDebug("Sanitized ID from '{OriginalId}' to '{SanitizedId}'", state.EvaluationId, sanitizedId);
        }

        var document = new SearchDocument
        {
            ["id"] = sanitizedId,
            ["title"] = state.Title,
            ["additionalInfo"] = state.AdditionalInfo,
            ["sourceUrl"] = state.SourceUrl,
            ["contentHash"] = state.ContentHash,
            ["status"] = state.Status,
            ["researchType"] = state.ResearchType,
            ["completionYear"] = state.CompletionYear,
            ["departments"] = state.Departments,
            ["chapter"] = state.Chapter,
            ["language"] = state.Language,
            ["crawledAt"] = state.CrawledAt,
            ["parsedAt"] = state.ParsedAt,
            ["artifacts"] = state.ArtifactNames?.ToArray() ?? Array.Empty<string>(),
            ["indexedAt"] = DateTimeOffset.UtcNow
        };

        // Generate embeddings if service is available and there's content
        if (embeddingService != null &&
            (!string.IsNullOrWhiteSpace(state.AdditionalInfo) || !string.IsNullOrWhiteSpace(state.Title)))
            try
            {
                var textToEmbed = string.IsNullOrWhiteSpace(state.AdditionalInfo)
                    ? state.Title
                    : $"{state.Title}\n\n{state.AdditionalInfo}";

                var embeddings = await embeddingService.GenerateEmbeddingAsync(textToEmbed, ct);
                document["contentVector"] = embeddings.ToArray();
                document["embeddingModel"] = embeddingModel;

                _logger.LogDebug("Generated embedding for {Id}", state.EvaluationId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to generate embedding for {Id}", state.EvaluationId);
                // Continue without embedding
            }

        return document;
    }
}