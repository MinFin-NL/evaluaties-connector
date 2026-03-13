namespace EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;

/// <summary>
///     Configuration options for ingesting documents with Azure Document Intelligence.
/// </summary>
public class IngestionOptions
{
    /// <summary>
    ///     Maximum number of concurrent PDF analysis operations.
    ///     Azure Document Intelligence tier limits:
    ///     - Free (F0): ~0.017 requests/second (1 per minute) - Use MaxDegreeOfParallelism = 1
    ///     - Standard (S0): ~15 requests/second - Use MaxDegreeOfParallelism = 3-5 (retry logic handles rate limits)
    ///     Recommendation: 3 for production (retry policies handle 429 gracefully)
    ///     Note: Service-level rate limiter caps at 10 concurrent, retry logic handles throttling
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 3;

    /// <summary>
    ///     Force reprocessing of PDFs even if they have already been processed.
    ///     Default: false (skip already processed documents for efficiency)
    /// </summary>
    public bool ForceReprocess { get; set; } = false;

    /// <summary>
    ///     Number of PDFs to process in parallel within a single policy folder.
    ///     This is separate from MaxDegreeOfParallelism (which controls policy folder parallelism).
    ///     Recommendation: 3-5 for Azure Standard tier (service-level semaphore caps at 10 concurrent)
    ///     Default: 5
    /// </summary>
    public int PdfBatchSize { get; set; } = 5;

    /// <summary>
    ///     Additional delay between processing batches in milliseconds.
    ///     The Azure Document Intelligence SDK already has built-in retry and exponential backoff.
    ///     This is for additional conservative rate limiting if needed.
    ///     Default: 0 (trust Azure SDK's built-in throttling)
    /// </summary>
    public int DelayBetweenBatches { get; set; } = 0;
}