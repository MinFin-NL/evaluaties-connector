namespace EvaluatiesConnector.Application.Ingestion.src.Stages.EvaluationDiscovery;

/// <summary>
///     Configuration options for discovering policy evaluation documents (beleidsevaluaties).
/// </summary>
public class DiscoveryOptions
{
    /// <summary>
    ///     Use predefined golden URLs for testing instead of discovering all documents.
    ///     Golden URLs are a small, fixed set of known policy documents for validation.
    /// </summary>
    public bool UseGoldenUrls { get; set; } = false;

    /// <summary>
    ///     Crawl a single specific URL (for debugging individual documents).
    ///     When specified, only this URL will be processed.
    /// </summary>
    public string? SingleUrl { get; set; }

    /// <summary>
    ///     Base URL for the policy evaluation website.
    /// </summary>
    public string BaseUrl { get; set; } = "https://evaluaties.rijksfinancien.nl/";

    /// <summary>
    ///     Delay between requests in milliseconds (rate limiting to be respectful to the server).
    ///     In parallel mode, this delay is divided by MaxDegreeOfParallelism.
    /// </summary>
    public int DelayBetweenRequests { get; set; } = 1000;

    /// <summary>
    ///     Maximum number of concurrent crawl operations.
    ///     - 1 or less: Sequential processing (no parallelism)
    ///     - 2-5: Recommended for production (respectful to servers)
    ///     - Higher: Use with caution, may overwhelm the server
    ///     Default: 3 (good balance between speed and being respectful)
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 5;

    /// <summary>
    ///     Maximum number of pages to discover from the listing.
    ///     Set to 0 or negative for unlimited (discover all pages).
    ///     Default: 0 (unlimited - discover all evaluaties)
    /// </summary>
    public int MaxPages { get; set; } = 0;

    /// <summary>
    ///     Enable change detection - skip crawling documents that haven't changed (ContentHash comparison).
    ///     When true, will load existing ingestion state and only re-crawl documents with different ContentHash.
    ///     Default: true (recommended for production to save time and API costs)
    /// </summary>
    public bool SkipUnchanged { get; set; } = true;

    /// <summary>
    ///     Enable debug mode - saves discovered URLs to a timestamped file in blob storage.
    ///     File format: debug/discovery-{timestamp}.txt with list of all discovered URLs.
    ///     Useful for diagnosing inconsistent URL counts between runs.
    /// </summary>
    public bool DebugMode { get; set; } = false;

    /// <summary>
    ///     Update only metadata fields (title, chapter, status, year, departments) without
    ///     resetting pipeline timestamps (IngestedAt, ExtractedAt, GeneratedAt).
    ///     Only IndexedAt is cleared so sync picks up the updated metadata.
    ///     Use this to fix metadata issues (e.g. encoding bugs) without re-processing PDFs.
    /// </summary>
    public bool MetadataOnly { get; set; } = false;
}