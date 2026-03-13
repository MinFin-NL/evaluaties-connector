namespace EvaluatiesConnector.Application.Ingestion.src.Stages.EntityExtraction;

/// <summary>
///     Configuration options for entity extraction
/// </summary>
public class EntityExtractionOptions
{
    /// <summary>
    ///     Base path to output documents folder
    /// </summary>
    public string BasePath { get; set; } = "../.output";

    /// <summary>
    ///     Number of policy folders to process in parallel (1-5 recommended, retry logic handles rate limits)
    /// </summary>
    public int MaxParallelPolicies { get; set; } = 5;

    /// <summary>
    ///     Number of chunks to process in parallel per policy (10-30 recommended)
    ///     Higher values hit Azure rate limits faster, triggering retry logic for max throughput.
    ///     Azure Text Analytics limit: 100 requests per 10 seconds
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 30;

    /// <summary>
    ///     Force reprocessing of chunks even if they already have entity enrichment.
    ///     Default: false (skip already processed chunks for efficiency)
    /// </summary>
    public bool ForceReprocess { get; set; } = false;
}