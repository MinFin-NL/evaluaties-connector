namespace EvaluatiesConnector.Application.Ingestion.src.Stages.EmbeddingGeneration;

/// <summary>
///     Configuration options for embedding generation
/// </summary>
public class EmbeddingGenerationOptions
{
    /// <summary>
    ///     Base path to output documents folder
    /// </summary>
    public string BasePath { get; set; } = "../.output";

    /// <summary>
    ///     Number of policy folders to process in parallel (1-5 recommended, retry logic handles rate limits)
    /// </summary>
    public int MaxParallelPolicies { get; set; } = 3;

    /// <summary>
    ///     Force reprocessing of chunks even if they already have embeddings.
    ///     Default: false (skip already processed chunks for efficiency)
    /// </summary>
    public bool ForceReprocess { get; set; } = false;
}