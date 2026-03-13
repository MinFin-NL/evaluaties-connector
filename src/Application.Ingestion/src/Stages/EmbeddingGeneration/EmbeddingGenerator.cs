using System.Text.Json;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Utilities;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.EmbeddingGeneration;

/// <summary>
///     Generates vector embeddings for enriched chunks using Azure OpenAI
/// </summary>
public class EmbeddingGenerationService(EvaluationStorageService storageService, OpenAIEmbeddingService embeddingService, ILogger<EmbeddingGenerationService> logger)
{
    private readonly EvaluationStorageService _storageService = storageService;
    private readonly OpenAIEmbeddingService _embeddingService = embeddingService;

    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ILogger<EmbeddingGenerationService> _logger = logger;

    /// <summary>
    ///     Process all evaluations and generate embeddings for enriched chunks
    /// </summary>
    public async Task GenerateAsync(
        EmbeddingGenerationOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new EmbeddingGenerationOptions();

        _logger.LogInformation(
            "Starting embedding generation process - Parallelism: {MaxParallel}, Force reprocess: {ForceReprocess}",
            options.MaxParallelPolicies, options.ForceReprocess);

        // Get all evaluation IDs from Table Storage
        _logger.LogInformation("Loading evaluation IDs from Table Storage...");
        var evaluationIdsList = await _storageService.GetAllEvaluationIdsAsync(ct);
        var evaluationIds = evaluationIdsList.ToArray();
        
        _logger.LogInformation("Found {EvaluationCount} evaluations to process", evaluationIds.Length);

        var totalChunksProcessed = 0;
        var totalEmbeddingsGenerated = 0;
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
                    var (chunks, embeddings) = await ProcessEvaluationAsync(evaluationId, options, token);

                    lock (lockObj)
                    {
                        totalChunksProcessed += chunks;
                        totalEmbeddingsGenerated += embeddings;
                    }
                });

            _logger.LogInformation(
                "Embedding generation complete: {TotalChunks} chunks, {TotalEmbeddings} embeddings, Model: {Model}, Dimensions: {Dimensions}D",
                totalChunksProcessed, totalEmbeddingsGenerated, _embeddingService.GetModelName(),
                _embeddingService.GetEmbeddingDimensions());
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "Embedding generation cancelled by user. Progress: {TotalChunks} chunks, {TotalEmbeddings} embeddings generated",
                totalChunksProcessed, totalEmbeddingsGenerated);
            throw; // Re-throw to propagate cancellation
        }
    }

    private async Task<(int chunksProcessed, int embeddingsGenerated)> ProcessEvaluationAsync(
        string evaluationId,
        EmbeddingGenerationOptions options,
        CancellationToken ct)
    {
        // Check if already generated (skip reprocessing unless forced)
        if (!options.ForceReprocess)
        {
            var checkState = await _storageService.LoadMetadataAsync(evaluationId, ct);
            
            if (checkState?.GeneratedAt.HasValue == true)
            {
                _logger.LogInformation("Skipping {EvaluationId} (already generated at {GeneratedAt})", 
                    evaluationId, checkState.GeneratedAt);
                return (0, 0);
            }
        }

        _logger.LogInformation("Processing evaluation: {EvaluationId}", evaluationId);

        // Load state to get artifact IDs
        var state = await _storageService.LoadMetadataAsync(evaluationId, ct);
        if (state == null || !state.ArtifactIds.Any())
        {
            _logger.LogWarning("No state or artifacts found for {EvaluationId}, marking as processed", evaluationId);
            
            // Mark as generated even with no artifacts so it doesn't get stuck
            var emptyState = await _storageService.LoadMetadataAsync(evaluationId, ct) ?? new IngestionState { EvaluationId = evaluationId };
            emptyState.GeneratedAt = DateTime.UtcNow;
            await _storageService.SaveMetadataAsync(emptyState, ct);
            
            return (0, 0);
        }

        var evaluationChunksProcessed = 0;
        var evaluationEmbeddingsGenerated = 0;

        foreach (var artifactName in state.ArtifactNames)
        {
            var chunkFile = EvaluationPathUtility.GetChunksPath(evaluationId, artifactName);

            _logger.LogInformation("Processing artifact: {ArtifactName}", artifactName);

            // Load chunks (already enriched with entities)
            var chunks = await _storageService.LoadJsonAsync<List<TextChunk>>(chunkFile, ct);

            if (chunks == null || chunks.Count == 0)
            {
                _logger.LogWarning("No chunks found in file {ChunkFile}", chunkFile);
                continue;
            }

            _logger.LogInformation("Generating embeddings for {ChunkCount} chunks in {ArtifactName}", chunks.Count,
                artifactName);

            // Extract content for batch embedding
            var contents = chunks.Select(c => c.ContentChunk).ToList();

            // Generate embeddings in batches
            var embeddings = await _embeddingService.GenerateBatchEmbeddingsAsync(contents, ct);

            // Add embeddings to chunks
            for (var i = 0; i < chunks.Count; i++)
            {
                chunks[i].ContentVector = embeddings[i];
                chunks[i].EmbeddingModel = _embeddingService.GetModelName();
                chunks[i].EmbeddingDimensions = _embeddingService.GetEmbeddingDimensions();
            }

            evaluationChunksProcessed += chunks.Count;
            evaluationEmbeddingsGenerated += embeddings.Count(e => e.Any(v => v != 0)); // Count non-zero vectors

            // Save chunks with embeddings back to the same file
            await _storageService.SaveJsonAsync(chunkFile, chunks, ct);

            _logger.LogInformation("Generated {EmbeddingCount} embeddings ({Dimensions}D vectors) for {ArtifactName}",
                embeddings.Count, _embeddingService.GetEmbeddingDimensions(), artifactName);
        }

        _logger.LogInformation("Completed evaluation embeddings for {EvaluationId}", evaluationId);
        
        // Update state to mark generation as complete
        var finalState = await _storageService.LoadMetadataAsync(evaluationId, ct) ?? new IngestionState { EvaluationId = evaluationId };
        finalState.GeneratedAt = DateTime.UtcNow;
        await _storageService.SaveMetadataAsync(finalState, ct);
        _logger.LogInformation("Marked {EvaluationId} as generated", evaluationId);
        
        return (evaluationChunksProcessed, evaluationEmbeddingsGenerated);
    }
}