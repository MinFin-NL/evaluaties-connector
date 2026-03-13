using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Application.Ingestion.src.Utilities;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;

public class DocumentIngestionService(
    EvaluationStorageService storageService,
    DocumentIntelligenceService documentIntelligence,
    ChunkingService chunkingService,
    HttpClient httpClient,
    ISystemClock clock,
    ILogger<DocumentIngestionService> logger)
{
    private readonly HttpClient _httpClient = httpClient;
    private readonly ISystemClock _clock = clock;

    public async Task IngestAsync(IngestionOptions? options = null, CancellationToken ct = default)
    {
        options ??= new IngestionOptions();

        // Get all evaluation IDs from Table Storage
        logger.LogInformation("Loading evaluation IDs from Table Storage...");
        var evaluationIdsList = await storageService.GetAllEvaluationIdsAsync(ct);
        var evaluationIds = evaluationIdsList.ToArray();
        
        logger.LogInformation(
            "Starting document ingestion: {EvaluationCount} evaluations, Parallelism: {Parallelism}, Force reprocess: {ForceReprocess}",
            evaluationIds.Length, GetParallelismDescription(options), options.ForceReprocess);

        if (options.MaxDegreeOfParallelism <= 1)
        {
            // Sequential processing
            foreach (var evaluationId in evaluationIds)
            {
                if (ct.IsCancellationRequested)
                {
                    logger.LogWarning("Processing cancelled by user");
                    break;
                }

                await ProcessEvaluationAsync(evaluationId, options, ct);
            }
        }
        else
        {
            // Parallel processing
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = options.MaxDegreeOfParallelism,
                CancellationToken = ct
            };

            var processedCount = 0;
            var totalCount = evaluationIds.Length;

            try
            {
                await Parallel.ForEachAsync(evaluationIds, parallelOptions, async (evaluationId, token) =>
                {
                    await ProcessEvaluationAsync(evaluationId, options, token);

                    // Thread-safe progress update
                    var current = Interlocked.Increment(ref processedCount);
                    if (current % 5 == 0 || current == totalCount)
                        logger.LogInformation("Progress: {Current}/{Total} evaluations processed ({Percentage:F1}%)",
                            current, totalCount, current * 100.0 / totalCount);
                });
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("Processing cancelled by user");
            }
        }

        logger.LogInformation("All documents ingested");
    }

    private string GetParallelismDescription(IngestionOptions options)
    {
        return options.MaxDegreeOfParallelism switch
        {
            <= 0 => "Sequential (no parallelism)",
            1 => "Sequential (1 at a time)",
            _ => $"{options.MaxDegreeOfParallelism} concurrent operations"
        };
    }

    private async Task ProcessEvaluationAsync(string evaluationId, IngestionOptions options, CancellationToken ct)
    {
        // Load state - discovery metadata is now part of state
        var state = await storageService.LoadMetadataAsync(evaluationId, ct);
        
        if (state == null)
        {
            logger.LogInformation("No state found for {EvaluationId}, skipping", evaluationId);
            return;
        }
        
        // Check if already ingested (skip reprocessing unless forced)
        if (!options.ForceReprocess)
        {
            if (state.IngestedAt.HasValue)
            {
                logger.LogInformation("Skipping {EvaluationId} (already ingested at {IngestedAt})", 
                    evaluationId, state.IngestedAt);
                return;
            }
        }

        if (state.ArtifactUrls == null || state.ArtifactUrls.Count == 0)
        {
            logger.LogInformation("No artifacts for {EvaluationTitle}, marking as processed", state.Title ?? evaluationId);
            
            // Mark as ingested even with no documents so it doesn't get stuck
            state.IngestedAt = _clock.UtcNow.UtcDateTime;
            await storageService.SaveMetadataAsync(state, ct);
            return;
        }

        logger.LogInformation("Processing evaluation: {EvaluationTitle}", state.Title);

        // Collect PDF artifacts for processing (filter by URL extension for now)
        var pdfArtifacts = state.ArtifactUrls
            .Where(url => url.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .Select((url, index) => new Artifact
            {
                Url = url,
                Name = state.ArtifactNames != null && index < state.ArtifactNames.Count 
                    ? state.ArtifactNames[index] 
                    : Path.GetFileName(url),
                ContentType = "application/pdf"
            })
            .ToList();

        if (pdfArtifacts.Count == 0)
        {
            logger.LogWarning("No PDFs to process for {EvaluationTitle}, marking as processed", state.Title);
            
            // Mark as ingested even with no PDFs so it doesn't get stuck
            state.IngestedAt = _clock.UtcNow.UtcDateTime;
            await storageService.SaveMetadataAsync(state, ct);
            return;
        }

        await ProcessPdfsBatchAsync(state, pdfArtifacts, evaluationId, options, ct);
    }

    private async Task ProcessPdfsBatchAsync(
        IngestionState state,
        List<Artifact> pdfArtifacts,
        string evaluationId,
        IngestionOptions options,
        CancellationToken ct)
    {
        logger.LogInformation("Batch processing {PdfCount} PDF(s) for evaluation {EvaluationTitle}", pdfArtifacts.Count,
            state.Title);

        try
        {
            var totalProcessed = 0;
            var batchSize = options.PdfBatchSize;

            // Process PDFs in batches of the configured size
            for (var i = 0; i < pdfArtifacts.Count; i += batchSize)
            {
                var batchItems = pdfArtifacts.Skip(i).Take(batchSize).ToList();
                var batchNumber = i / batchSize + 1;
                var totalBatches = (int)Math.Ceiling((double)pdfArtifacts.Count / batchSize);

                logger.LogInformation("Processing batch {BatchNumber}/{TotalBatches} ({PdfCount} PDFs)", batchNumber,
                    totalBatches, batchItems.Count);

                try
                {
                    // Process PDFs in parallel within the batch
                    var batchProcessedCount = 0;
                    var lockObj = new object();

                    await Parallel.ForEachAsync(batchItems,
                        new ParallelOptions { MaxDegreeOfParallelism = batchSize, CancellationToken = ct },
                        async (artifact, token) =>
                        {
                            try
                            {
                                logger.LogInformation("Processing artifact: {ArtifactName}", artifact.Name);

                                // Download PDF from URL
                                logger.LogDebug("Downloading PDF from {Url}", artifact.Url);
                                var response = await _httpClient.GetAsync(artifact.Url, token);
                                if (!response.IsSuccessStatusCode)
                                {
                                    logger.LogWarning("Failed to download PDF {ArtifactName} - Status: {StatusCode}",
                                        artifact.Name, response.StatusCode);
                                    return;
                                }

                                var pdfBytes = await response.Content.ReadAsByteArrayAsync(token);
                                if (pdfBytes == null || pdfBytes.Length == 0)
                                {
                                    logger.LogWarning("Downloaded PDF is empty: {ArtifactName}", artifact.Name);
                                    return;
                                }

                                // Save PDF to artifact folder
                                var pdfPath = EvaluationPathUtility.GetArtifactPath(evaluationId, artifact.Name);
                                await storageService.SaveBytesAsync(pdfPath, pdfBytes, token);
                                logger.LogDebug("Saved PDF to {Path} ({Size:N0} bytes)", pdfPath, pdfBytes.Length);

                                // Perform complete analysis with Document Intelligence
                                var (analyzedDoc, semanticChunks) =
                                    await documentIntelligence.AnalyzeCompleteDocumentAsync(
                                        pdfBytes,
                                        state.EvaluationId,
                                        state.Title ?? string.Empty,
                                        artifact.Name,
                                        artifact.Url,
                                        state.SourceUrl,
                                        token);

                                // Convert semantic chunks to TextChunks using the better ChunkingService
                                var textChunks =
                                    chunkingService.CreateRagChunks(semanticChunks, state.EvaluationId, artifact.Name);

                                logger.LogInformation(
                                    "Created {RagChunkCount} RAG chunks from {SemanticChunkCount} semantic chunks for {ArtifactName}",
                                    textChunks.Count, semanticChunks.Count, artifact.Name);

                                // Save parsed document to artifact folder
                                var parsedPath = EvaluationPathUtility.GetParsedDocumentPath(evaluationId, artifact.Name);
                                var parsedDocumentUrl = await storageService.SaveJsonAsync(parsedPath, analyzedDoc, token);
                                logger.LogDebug("Saved parsed document to {Path}", parsedPath);

                                // Enrich chunks with evaluation metadata BEFORE saving
                                foreach (var chunk in textChunks)
                                {
                                    chunk.EvaluationId = state.EvaluationId;
                                    chunk.ArtifactName = artifact.Name;
                                    chunk.SourceUrl = state.SourceUrl; // Original evaluation page for citations
                                    chunk.ArtifactUrl = artifact.Url; // PDF download URL
                                    chunk.ParsedDocumentUrl =
                                        parsedDocumentUrl; // Blob storage URL for full analysis
                                    chunk.EvaluationTitle = state.Title ?? string.Empty;
                                    chunk.Status = state.Status;
                                    chunk.ResearchType = state.ResearchType;
                                    chunk.CompletionYear = state.CompletionYear;
                                    chunk.Departments = state.Departments;
                                    chunk.Chapter = state.Chapter;
                                }

                                // Save chunks to artifact folder
                                var chunksPath = EvaluationPathUtility.GetChunksPath(evaluationId, artifact.Name);
                                await storageService.SaveJsonAsync(chunksPath, textChunks, token);

                                logger.LogInformation("{ArtifactName}: {ChunkCount} RAG chunks processed",
                                    artifact.Name, textChunks.Count);

                                // Thread-safe counter increment
                                lock (lockObj)
                                {
                                    batchProcessedCount++;
                                    totalProcessed++;
                                }
                            }
                            catch (Exception ex)
                            {
                                logger.LogError(ex, "Error processing {ArtifactName}", artifact.Name);
                            }
                        });

                    logger.LogInformation("Batch {BatchNumber} processed {ProcessedCount}/{TotalCount} PDFs",
                        batchNumber, batchProcessedCount, batchItems.Count);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Batch {BatchNumber} processing failed", batchNumber);
                    // Individual artifacts in batch may have succeeded before failure
                    // Continue with next batch
                }
            }

            logger.LogInformation("Total processed {ProcessedCount}/{TotalCount} PDFs for evaluation {EvaluationTitle}",
                totalProcessed, pdfArtifacts.Count, state.Title);
            
            // Update state to mark ingestion as complete
            state.IngestedAt = DateTime.UtcNow;
            await storageService.SaveMetadataAsync(state, ct);
            logger.LogInformation("Marked {EvaluationId} as ingested", evaluationId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Batch processing failed for evaluation {EvaluationTitle}", state.Title);
        }
    }


}