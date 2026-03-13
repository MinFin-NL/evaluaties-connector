using System.Diagnostics;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EvaluationDiscovery;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EntityExtraction;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EmbeddingGeneration;
using EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Pipeline;

/// <summary>
/// Orchestrates the full pipeline execution with fail-fast error handling.
/// Used by both CLI and Azure Functions.
/// </summary>
public class PipelineRunner
{
    private readonly PipelineServiceFactory _factory;
    private readonly ILogger<PipelineRunner> _logger;
    private readonly string _runId;

    public PipelineRunner(PipelineServiceFactory factory, ILogger<PipelineRunner> logger)
    {
        _factory = factory;
        _logger = logger;
        _runId = Guid.NewGuid().ToString();
    }

    public string RunId => _runId;

    /// <summary>
    /// Runs the complete pipeline: Discover → Ingest → Extract → Generate → Sync
    /// Fails fast on first error.
    /// </summary>
    public async Task<PipelineResult> RunFullPipelineAsync(PipelineOptions options, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var metrics = new Dictionary<string, object>();

        try
        {
            _logger.LogInformation("Starting full pipeline execution (GoldenOnly={GoldenOnly}, Parallelism={Parallelism}, Force={Force})",
                options.GoldenOnly, options.Parallelism, options.Force);

            // Stage 1: Discover
            await RunDiscoverAsync(options, metrics, ct);
            
            // Stage 2: Ingest
            await RunIngestAsync(options, metrics, ct);
            
            // Stage 3: Extract
            await RunExtractAsync(options, metrics, ct);
            
            // Stage 4: Generate
            await RunGenerateAsync(options, metrics, ct);
            
            // Stage 5: Sync
            await RunSyncAsync(options, metrics, ct);

            stopwatch.Stop();
            _logger.LogInformation("Pipeline completed successfully in {Duration}", stopwatch.Elapsed);
            
            return PipelineResult.Succeeded(stopwatch.Elapsed, metrics);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            var failedStage = DetermineFailedStage(ex);
            _logger.LogError(ex, "Pipeline failed at stage: {Stage}", failedStage);
            
            return PipelineResult.Failed(failedStage, ex.Message, stopwatch.Elapsed);
        }
    }

    public async Task RunDiscoverAsync(PipelineOptions options, Dictionary<string, object> metrics, CancellationToken ct = default)
    {
        _logger.LogInformation("Stage 1/5: Discovering evaluaties");
        
        var activityLog = _factory.CreateActivityLogService();
        await using var tracker = new ActivityTracker(
            activityLog,
            _runId,
            PipelineStage.Discovery,
            options.TriggeredBy,
            new { UseGoldenUrls = options.GoldenOnly });
        
        await tracker.StartAsync();
        
        try
        {
            var httpClient = new HttpClient();
            var service = await _factory.CreateDiscoveryServiceAsync(httpClient);
            var discoveryOptions = new DiscoveryOptions
            {
                UseGoldenUrls = options.GoldenOnly
            };
            
            var result = await service.DiscoverAsync(discoveryOptions, ct);
            metrics["DiscoveredCount"] = result.SuccessfulDocuments.Count;
            
            _logger.LogInformation("Discovered {Count} evaluaties", result.SuccessfulDocuments.Count);
            
            await tracker.CompleteAsync(
                totalItems: result.TotalUrlsDiscovered,
                processedItems: result.SuccessfulDocuments.Count,
                failedItems: result.FailedUrls.Count,
                skippedItems: result.SkippedUrls.Count + result.UnchangedDocuments.Count);
        }
        catch (Exception ex)
        {
            await tracker.FailAsync(ex);
            throw;
        }
    }

    public async Task RunIngestAsync(PipelineOptions options, Dictionary<string, object> metrics, CancellationToken ct = default)
    {
        _logger.LogInformation("Stage 2/5: Ingesting documents");
        
        var activityLog = _factory.CreateActivityLogService();
        await using var tracker = new ActivityTracker(
            activityLog,
            _runId,
            PipelineStage.Ingestion,
            options.TriggeredBy,
            new { Parallelism = options.Parallelism, ForceReprocess = options.Force });
        
        await tracker.StartAsync();
        
        try
        {
            // Get counts before ingestion
            var metadataService = _factory.CreateMetadataTableService();
            var statesBefore = await metadataService.QueryMetadataAsync(filter: null, ct);
            var totalDocs = statesBefore.Count;
            var ingestedBefore = statesBefore.Count(s => s.IngestedAt.HasValue);
            
            var service = await _factory.CreateIngestionServiceAsync();
            var ingestionOptions = new IngestionOptions
            {
                ForceReprocess = options.Force,
                MaxDegreeOfParallelism = options.Parallelism
            };
            
            await service.IngestAsync(ingestionOptions, ct);
            
            // Get counts after ingestion
            var statesAfter = await metadataService.QueryMetadataAsync(filter: null, ct);
            var ingestedAfter = statesAfter.Count(s => s.IngestedAt.HasValue);
            var newlyIngested = ingestedAfter - ingestedBefore;
            var skipped = totalDocs - newlyIngested;
            
            metrics["IngestedDocuments"] = "completed";
            
            _logger.LogInformation("Document ingestion completed");
            
            await tracker.CompleteAsync(
                totalItems: totalDocs,
                processedItems: newlyIngested,
                skippedItems: skipped);
        }
        catch (Exception ex)
        {
            await tracker.FailAsync(ex);
            throw;
        }
    }

    public async Task RunExtractAsync(PipelineOptions options, Dictionary<string, object> metrics, CancellationToken ct = default)
    {
        _logger.LogInformation("Stage 3/5: Extracting entities");
        
        var activityLog = _factory.CreateActivityLogService();
        await using var tracker = new ActivityTracker(
            activityLog,
            _runId,
            PipelineStage.Extraction,
            options.TriggeredBy,
            new { Parallelism = options.Parallelism, ForceReprocess = options.Force });
        
        await tracker.StartAsync();
        
        try
        {
            // Get counts before extraction
            var metadataService = _factory.CreateMetadataTableService();
            var statesBefore = await metadataService.QueryMetadataAsync(filter: null, ct);
            var totalDocs = statesBefore.Count;
            var extractedBefore = statesBefore.Count(s => s.ExtractedAt.HasValue);
            
            var service = await _factory.CreateEntityExtractionServiceAsync();
            var extractionOptions = new EntityExtractionOptions
            {
                MaxParallelPolicies = options.Parallelism,
                MaxDegreeOfParallelism = 30,
                ForceReprocess = options.Force
            };
            
            await service.ExtractAsync(extractionOptions, ct);
            
            // Get counts after extraction
            var statesAfter = await metadataService.QueryMetadataAsync(filter: null, ct);
            var extractedAfter = statesAfter.Count(s => s.ExtractedAt.HasValue);
            var newlyExtracted = extractedAfter - extractedBefore;
            var skipped = totalDocs - newlyExtracted;
            
            metrics["ExtractedEntities"] = "completed";
            
            _logger.LogInformation("Entity extraction completed");
            
            await tracker.CompleteAsync(
                totalItems: totalDocs,
                processedItems: newlyExtracted,
                skippedItems: skipped);
        }
        catch (Exception ex)
        {
            await tracker.FailAsync(ex);
            throw;
        }
    }

    public async Task RunGenerateAsync(PipelineOptions options, Dictionary<string, object> metrics, CancellationToken ct = default)
    {
        _logger.LogInformation("Stage 4/5: Generating embeddings");
        
        var activityLog = _factory.CreateActivityLogService();
        await using var tracker = new ActivityTracker(
            activityLog,
            _runId,
            PipelineStage.Generation,
            options.TriggeredBy,
            new { Parallelism = options.Parallelism, ForceReprocess = options.Force });
        
        await tracker.StartAsync();
        
        try
        {
            // Get counts before generation
            var metadataService = _factory.CreateMetadataTableService();
            var statesBefore = await metadataService.QueryMetadataAsync(filter: null, ct);
            var totalDocs = statesBefore.Count;
            var generatedBefore = statesBefore.Count(s => s.GeneratedAt.HasValue);
            
            var service = await _factory.CreateEmbeddingGenerationServiceAsync();
            var embeddingOptions = new EmbeddingGenerationOptions
            {
                MaxParallelPolicies = options.Parallelism,
                ForceReprocess = options.Force
            };
            
            await service.GenerateAsync(embeddingOptions, ct);
            
            // Get counts after generation
            var statesAfter = await metadataService.QueryMetadataAsync(filter: null, ct);
            var generatedAfter = statesAfter.Count(s => s.GeneratedAt.HasValue);
            var newlyGenerated = generatedAfter - generatedBefore;
            var skipped = totalDocs - newlyGenerated;
            
            metrics["GeneratedEmbeddings"] = "completed";
            
            _logger.LogInformation("Embedding generation completed");
            
            await tracker.CompleteAsync(
                totalItems: totalDocs,
                processedItems: newlyGenerated,
                skippedItems: skipped);
        }
        catch (Exception ex)
        {
            await tracker.FailAsync(ex);
            throw;
        }
    }

    public async Task RunSyncAsync(PipelineOptions options, Dictionary<string, object> metrics, CancellationToken ct = default)
    {
        _logger.LogInformation("Stage 5/5: Syncing to Azure AI Search");
        
        var activityLog = _factory.CreateActivityLogService();
        await using var tracker = new ActivityTracker(
            activityLog,
            _runId,
            PipelineStage.Indexing,
            options.TriggeredBy,
            null);
        
        await tracker.StartAsync();
        
        try
        {
            var service = await _factory.CreateSyncServiceAsync();
            var syncOptions = new SyncOptions { ForceFull = options.Force };
            
            var result = await service.SyncAsync(syncOptions, ct);
            
            metrics["AddedCount"] = result.AddedCount;
            metrics["UpdatedCount"] = result.UpdatedCount;
            metrics["DeletedCount"] = result.DeletedCount;
            metrics["FailedCount"] = result.FailedCount;
            
            _logger.LogInformation("Sync to Azure AI Search completed - Added: {Added}, Updated: {Updated}, Deleted: {Deleted}, Failed: {Failed}",
                result.AddedCount, result.UpdatedCount, result.DeletedCount, result.FailedCount);
            
            int total = result.AddedCount + result.UpdatedCount + result.DeletedCount + result.FailedCount;
            await tracker.CompleteAsync(
                totalItems: total,
                processedItems: result.AddedCount + result.UpdatedCount,
                failedItems: result.FailedCount,
                skippedItems: 0,
                additionalInfo: $"Added: {result.AddedCount}, Updated: {result.UpdatedCount}, Deleted: {result.DeletedCount}, Failed: {result.FailedCount}");
        }
        catch (Exception ex)
        {
            await tracker.FailAsync(ex);
            throw;
        }
    }

    private string DetermineFailedStage(Exception ex)
    {
        // Simple heuristic based on exception type/message
        var message = ex.Message.ToLowerInvariant();
        
        if (message.Contains("discover")) return "Discover";
        if (message.Contains("ingest") || message.Contains("document intelligence")) return "Ingest";
        if (message.Contains("extract") || message.Contains("text analytics") || message.Contains("entit")) return "Extract";
        if (message.Contains("embedding") || message.Contains("openai")) return "Generate";
        if (message.Contains("sync") || message.Contains("search") || message.Contains("index")) return "Sync";
        
        return "Unknown";
    }
}
