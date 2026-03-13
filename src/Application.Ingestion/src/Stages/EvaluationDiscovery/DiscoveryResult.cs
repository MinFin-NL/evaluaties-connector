using EvaluatiesConnector.Domain.Models;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.EvaluationDiscovery;

/// <summary>
///     Result of a discovery operation, containing statistics and details about discovered evaluaties.
/// </summary>
public class DiscoveryResult
{
    /// <summary>
    ///     Total number of URLs discovered/provided for crawling.
    /// </summary>
    public int TotalUrlsDiscovered { get; set; }

    /// <summary>
    ///     Documents that were successfully crawled and saved.
    /// </summary>
    public List<CrawledDocument> SuccessfulDocuments { get; set; } = new();

    /// <summary>
    ///     URLs that were skipped (not policy documents or filtered out).
    /// </summary>
    public List<string> SkippedUrls { get; set; } = new();

    /// <summary>
    ///     URLs that failed to process due to errors.
    /// </summary>
    public List<string> FailedUrls { get; set; } = new();

    /// <summary>
    ///     When the crawl operation started.
    /// </summary>
    public DateTime StartTime { get; set; }

    /// <summary>
    ///     When the crawl operation completed.
    /// </summary>
    public DateTime EndTime { get; set; }

    /// <summary>
    ///     Total duration of the crawl operation.
    /// </summary>
    public TimeSpan Duration => EndTime - StartTime;

    /// <summary>
    ///     Total number of URLs processed (successful + skipped + failed).
    /// </summary>
    public int TotalProcessed => SuccessfulDocuments.Count + SkippedUrls.Count + FailedUrls.Count;

    /// <summary>
    ///     New evaluaties discovered (no prior state file).
    /// </summary>
    public List<string> NewDocuments { get; set; } = new();

    /// <summary>
    ///     Evaluaties that changed (ContentHash different).
    /// </summary>
    public List<string> UpdatedDocuments { get; set; } = new();

    /// <summary>
    ///     Evaluaties that are unchanged and skipped (ContentHash matches).
    /// </summary>
    public List<string> UnchangedDocuments { get; set; } = new();

    /// <summary>
    ///     Evaluaties marked as deleted (removed from website).
    /// </summary>
    public List<string> MarkedForDeletion { get; set; } = new();

    /// <summary>
    ///     Whether safety checks failed during deletion detection.
    /// </summary>
    public bool SafetyChecksFailed { get; set; }

    /// <summary>
    ///     Reason why safety checks failed (if applicable).
    /// </summary>
    public string? SafetyFailureReason { get; set; }
}