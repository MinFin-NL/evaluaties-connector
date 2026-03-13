using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Application.Ingestion.src.Utilities;
using EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;

public class DocumentParsingService(
    EvaluationStorageService storageService,
    DocumentIntelligenceService documentIntelligence,
    ChunkingService chunkingService,
    HttpClient httpClient,
    ISystemClock clock,
    ILogger<DocumentParsingService> logger)
{
    private readonly HttpClient _httpClient = httpClient;
    private readonly ISystemClock _clock = clock;

    public async Task ParseAsync(ParsingOptions? options = null, CancellationToken ct = default)
    {
        options ??= new ParsingOptions();

        // Get all evaluation IDs from Table Storage
        logger.LogInformation("Loading evaluation IDs from Table Storage...");
        var evaluationIdsList = await storageService.GetAllEvaluationIdsAsync(ct);
        var evaluationIds = evaluationIdsList.ToArray();
        
        logger.LogInformation(
            "Starting PDF processing: {EvaluationCount} evaluations, Parallelism: {Parallelism}, Force reprocess: {ForceReprocess}",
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

        logger.LogInformation("All PDFs processed");
    }

    private string GetParallelismDescription(ParsingOptions options)
    {
        return options.MaxDegreeOfParallelism switch
        {
            <= 0 => "Sequential (no parallelism)",
            1 => "Sequential (1 at a time)",
            _ => $"{options.MaxDegreeOfParallelism} concurrent operations"
        };
    }

    private async Task ProcessEvaluationAsync(string evaluationId, ParsingOptions options, CancellationToken ct)
    {
        var discoveryPath = EvaluationPathUtility.GetDiscoveryPath(evaluationId);

        if (!await storageService.ExistsAsync(discoveryPath, ct))
        {
            logger.LogInformation("No discovery.json found for {EvaluationId}, skipping", evaluationId);
            return;
        }

        // Load evaluation discovery data
        var evaluation = await storageService.LoadJsonAsync<CrawledDocument>(discoveryPath, ct);

        if (evaluation?.Artifacts == null || evaluation.Artifacts.Length == 0)
        {
            logger.LogInformation("No artifacts for {EvaluationTitle}, skipping", evaluation?.Title ?? evaluationId);
            return;
        }

        logger.LogInformation("Processing evaluation: {EvaluationTitle}", evaluation.Title);

        // Collect PDF artifacts for processing
        var pdfArtifacts = new List<Artifact>();
        foreach (var artifact in evaluation.Artifacts)
        {
            if (artifact.ContentType != "application/pdf")
                continue;

            // Check if already processed (skip if not forcing reprocess)
            if (!options.ForceReprocess)
            {
                var parsedPath = EvaluationPathUtility.GetParsedDocumentPath(evaluationId, artifact.Name);
                if (await storageService.ExistsAsync(parsedPath, ct))
                {
                    logger.LogInformation("Skipping {ArtifactName} (already processed)", artifact.Name);
                    continue;
                }
            }

            pdfArtifacts.Add(artifact);
        }

        if (pdfArtifacts.Count == 0)
        {
            logger.LogWarning("No PDFs to process or all already processed for {EvaluationTitle}", evaluation.Title);
            return;
        }

        await ProcessPdfsBatchAsync(evaluation, pdfArtifacts, evaluationId, options, ct);
    }

    private async Task ProcessPdfsBatchAsync(
        CrawledDocument evaluation,
        List<Artifact> pdfArtifacts,
        string evaluationId,
        ParsingOptions options,
        CancellationToken ct)
    {
        logger.LogInformation("Batch processing {PdfCount} PDF(s) for evaluation {EvaluationTitle}", pdfArtifacts.Count,
            evaluation.Title);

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
                                        evaluation.Id,
                                        evaluation.Title ?? string.Empty,
                                        artifact.Name,
                                        artifact.Url,
                                        evaluation.SourceUrl,
                                        token);

                                // Upload analyzed document to blob storage (REQUIRED)
                                logger.LogDebug("Uploading analyzed document to blob storage for {ArtifactName}",
                                    artifact.Name);
                                string? parsedDocumentUrl = null;
                                try
                                {
                                    parsedDocumentUrl = await storageService.UploadParsedDocumentAsync(
                                        evaluation.Id,
                                        artifact.Name,
                                        analyzedDoc,
                                        token);
                                    logger.LogInformation("Uploaded to blob storage: {Url}", parsedDocumentUrl);
                                }
                                catch (Exception ex)
                                {
                                    logger.LogError(ex,
                                        "CRITICAL: Failed to upload analyzed document to blob storage for {ArtifactName}",
                                        artifact.Name);
                                    throw; // Fail hard - this is critical for search_content auto-fetch
                                }

                                // Convert semantic chunks to TextChunks using the better ChunkingService
                                var textChunks =
                                    chunkingService.CreateRagChunks(semanticChunks, evaluation.Id, artifact.Name);

                                logger.LogInformation(
                                    "Created {RagChunkCount} RAG chunks from {SemanticChunkCount} semantic chunks for {ArtifactName}",
                                    textChunks.Count, semanticChunks.Count, artifact.Name);

                                // Enrich chunks with evaluation metadata BEFORE saving
                                foreach (var chunk in textChunks)
                                {
                                    chunk.EvaluationId = evaluation.Id;
                                    chunk.ArtifactName = artifact.Name;
                                    chunk.SourceUrl = evaluation.SourceUrl; // Original evaluation page for citations
                                    chunk.ArtifactUrl = artifact.Url; // PDF download URL
                                    chunk.ParsedDocumentUrl =
                                        parsedDocumentUrl; // Blob storage URL for full analysis
                                    chunk.EvaluationTitle = evaluation.Title ?? string.Empty;
                                    chunk.Status = evaluation.Status;
                                    chunk.ResearchType = evaluation.ResearchType;
                                    chunk.CompletionYear = evaluation.CompletionYear;
                                    chunk.Departments = evaluation.Departments;
                                    chunk.Chapter = evaluation.Chapter;
                                }

                                // Save parsed document to artifact folder
                                var parsedPath = EvaluationPathUtility.GetParsedDocumentPath(evaluationId, artifact.Name);
                                await storageService.SaveJsonAsync(parsedPath, analyzedDoc, token);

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
                totalProcessed, pdfArtifacts.Count, evaluation.Title);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Batch processing failed for evaluation {EvaluationTitle}", evaluation.Title);
        }
    }

}