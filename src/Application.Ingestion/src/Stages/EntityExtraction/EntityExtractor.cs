using System.Text.Json;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Utilities;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.EntityExtraction;

/// <summary>
///     Extracts entities and key phrases from chunks using Azure Text Analytics
/// </summary>
public class EntityExtractionService
{
    private readonly EvaluationStorageService _storageService;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ISystemClock _clock;
    private readonly ILogger<EntityExtractionService> _logger;
    private readonly TextAnalyticsService _textAnalytics;

    public EntityExtractionService(EvaluationStorageService storageService, TextAnalyticsService textAnalytics, ISystemClock clock, ILogger<EntityExtractionService> logger)
    {
        _storageService = storageService;
        _textAnalytics = textAnalytics;
        _clock = clock;
        _logger = logger;
        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    /// <summary>
    ///     Process all evaluations and enrich chunks with entities/keywords
    /// </summary>
    public async Task ExtractAsync(EntityExtractionOptions? options = null, CancellationToken ct = default)
    {
        options ??= new EntityExtractionOptions();

        _logger.LogInformation(
            "Starting entity enrichment process - Evaluation parallelism: {EvaluationParallel}, Chunk parallelism: {ChunkParallel}, Force reprocess: {ForceReprocess}",
            options.MaxParallelPolicies, options.MaxDegreeOfParallelism, options.ForceReprocess);

        // Get all evaluation IDs from Table Storage
        _logger.LogInformation("Loading evaluation IDs from Table Storage...");
        var evaluationIdsList = await _storageService.GetAllEvaluationIdsAsync(ct);
        var evaluationIds = evaluationIdsList.ToArray();
        
        _logger.LogInformation("Found {EvaluationCount} evaluations to process", evaluationIds.Length);

        var totalChunksProcessed = 0;
        var totalEntitiesExtracted = 0;
        var lockObj = new object();

        try
        {
            await Parallel.ForEachAsync(
                evaluationIds,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = options.MaxParallelPolicies,
                    CancellationToken = ct
                },
                async (evaluationId, token) =>
                {
                    var (chunks, entities) = await ProcessEvaluationAsync(evaluationId, options, token);

                    lock (lockObj)
                    {
                        totalChunksProcessed += chunks;
                        totalEntitiesExtracted += entities;
                    }
                });

            _logger.LogInformation(
                "Entity enrichment complete: {TotalChunks} chunks processed, {TotalEntities} entities extracted",
                totalChunksProcessed, totalEntitiesExtracted);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "Entity enrichment cancelled by user. Progress: {TotalChunks} chunks processed, {TotalEntities} entities extracted",
                totalChunksProcessed, totalEntitiesExtracted);
            throw; // Re-throw to propagate cancellation
        }
    }

    private async Task<(int chunksProcessed, int entitiesExtracted)> ProcessEvaluationAsync(
        string evaluationId,
        EntityExtractionOptions options,
        CancellationToken ct)
    {
        // Check if already extracted (skip reprocessing unless forced)
        if (!options.ForceReprocess)
        {
            var state = await _storageService.LoadMetadataAsync(evaluationId, ct);
            
            if (state?.ExtractedAt.HasValue == true)
            {
                _logger.LogInformation("Skipping {EvaluationId} (already extracted at {ExtractedAt})", 
                    evaluationId, state.ExtractedAt);
                return (0, 0);
            }
        }

        _logger.LogInformation("Processing evaluation: {EvaluationId}", evaluationId);

        // Load state to get artifact IDs
        var state2 = await _storageService.LoadMetadataAsync(evaluationId, ct);
        if (state2 == null || !state2.ArtifactIds.Any())
        {
            _logger.LogWarning("No state or artifacts found for {EvaluationId}, marking as processed", evaluationId);
            
            // Mark as extracted even with no artifacts so it doesn't get stuck
            var emptyState = await _storageService.LoadMetadataAsync(evaluationId, ct) ?? new IngestionState { EvaluationId = evaluationId };
            emptyState.ExtractedAt = DateTime.UtcNow;
            await _storageService.SaveMetadataAsync(emptyState, ct);
            
            return (0, 0);
        }
        
        _logger.LogInformation("Found {Count} artifacts for {EvaluationId}", 
            state2.ArtifactIds.Count, evaluationId);

        var evaluationChunksProcessed = 0;
        var evaluationEntitiesExtracted = 0;

        foreach (var artifactName in state2.ArtifactNames)
        {
            var chunkFile = EvaluationPathUtility.GetChunksPath(evaluationId, artifactName);

            _logger.LogInformation("Processing artifact: {ArtifactName}", artifactName);

            // Load chunks
            var chunks = await _storageService.LoadJsonAsync<List<TextChunk>>(chunkFile, ct);

            if (chunks == null || chunks.Count == 0)
            {
                _logger.LogWarning("No chunks found in file {ChunkFile}", chunkFile);
                continue;
            }

            _logger.LogInformation("Processing {ChunkCount} chunks for {ArtifactName}", chunks.Count, artifactName);

            // Enrich chunks with entities and key phrases in parallel
            var chunkCount = 0;
            var lockObj = new object();

            await Parallel.ForEachAsync(chunks,
                new ParallelOptions { MaxDegreeOfParallelism = options.MaxDegreeOfParallelism, CancellationToken = ct },
                async (chunk, token) =>
                {
                    var enrichment = await _textAnalytics.ExtractEntitiesAsync(chunk.ContentChunk, token);

                    // Update chunk with enrichment data
                    chunk.Organizations = enrichment.Organizations;
                    chunk.Locations = enrichment.Locations;
                    chunk.Persons = enrichment.Persons;
                    chunk.Dates = enrichment.Dates;
                    chunk.EnrichedAt = _clock.UtcNow;

                    // Thread-safe counter increment
                    lock (lockObj)
                    {
                        evaluationEntitiesExtracted += enrichment.TotalEntities;
                        chunkCount++;

                        // Progress indicator every 25 chunks
                        if (chunkCount % 25 == 0)
                            _logger.LogDebug("Processed {Current}/{Total} chunks for {ArtifactName}", chunkCount,
                                chunks.Count, artifactName);
                    }
                });

            evaluationChunksProcessed += chunks.Count;

            // Save enriched chunks back to the same file (overwrite)
            _logger.LogDebug("Saving enriched chunks back to {ChunkFile}", chunkFile);
            await _storageService.SaveJsonAsync(chunkFile, chunks, ct);

            var orgCount = chunks.Sum(c => c.Organizations.Count);
            var locCount = chunks.Sum(c => c.Locations.Count);
            _logger.LogInformation("Enriched {ChunkCount} chunks: {OrgCount} organizations, {LocCount} locations",
                chunks.Count, orgCount, locCount);
        }

        _logger.LogInformation("Completed evaluation enrichment for {EvaluationId}", evaluationId);
        
        // Update state to mark extraction as complete
        var finalState = await _storageService.LoadMetadataAsync(evaluationId, ct) ?? new IngestionState { EvaluationId = evaluationId };
        finalState.ExtractedAt = DateTime.UtcNow;
        await _storageService.SaveMetadataAsync(finalState, ct);
        _logger.LogInformation("Marked {EvaluationId} as extracted", evaluationId);
        
        return (evaluationChunksProcessed, evaluationEntitiesExtracted);
    }
}