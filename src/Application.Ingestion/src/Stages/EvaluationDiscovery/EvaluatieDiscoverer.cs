using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Identity;
using Azure.Storage.Blobs;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Application.Ingestion.src.Utilities;
using HtmlAgilityPack;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.EvaluationDiscovery;

public class EvaluationDiscoveryService
{
    private static readonly string[] GoldenSeedUrls =
    {
        "https://evaluaties.rijksfinancien.nl/beleidsevaluatie/onderzoek/ibo-doelmatig-hoger-onderwijs",
        "https://evaluaties.rijksfinancien.nl/beleidsevaluatie/onderzoek/ibo-klimaat",
        "https://evaluaties.rijksfinancien.nl/beleidsevaluatie/onderzoek/gehandicaptenzorg",
        "https://evaluaties.rijksfinancien.nl/beleidsevaluatie/onderzoek/versterkte-internationale-rechtsorde-0",
        "https://evaluaties.rijksfinancien.nl/beleidsevaluatie/onderzoek/schuldsaneringlopende-inschrijvingleningen",
        "https://evaluaties.rijksfinancien.nl/beleidsevaluatie/onderzoek/deelnemingenbeleid-financieringsactiviteiten-publiek%02private-sector"
    };

    private readonly HttpClient _httpClient;
    private readonly EvaluationStorageService _storageService;
    private readonly ISystemClock _clock;
    private readonly ILogger<EvaluationDiscoveryService> _logger;

    public EvaluationDiscoveryService(IConfiguration config, EvaluationStorageService storageService, HttpClient httpClient, ISystemClock clock, ILogger<EvaluationDiscoveryService> logger)
    {
        _logger = logger;
        _storageService = storageService;
        _clock = clock;
        _httpClient = httpClient;
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "EvaluatiesConnector/1.0");
    }

    /// <summary>
    ///     Load ingestion state for an evaluation.
    /// </summary>
    private async Task<IngestionState?> LoadIngestionStateAsync(string evaluationId)
    {
        try
        {
            return await _storageService.LoadMetadataAsync(evaluationId);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     Save ingestion state for an evaluation.
    /// </summary>
    private async Task SaveIngestionStateAsync(IngestionState state, CrawledDocument document)
    {
        // Store artifact IDs (generated from evaluationId-name, used as folder names in storage)
        state.ArtifactIds = document.Artifacts
            .Select(a => ArtifactIdGenerator.Generate(document.Title, a.Name))
            .ToList();
        
        // Store artifact names for display purposes
        state.ArtifactNames = document.Artifacts
            .Select(a => a.Name)
            .ToList();
        
        await _storageService.SaveMetadataAsync(state);
    }

    /// <summary>
    ///     Get all evaluation IDs that have state files (previously indexed).
    /// </summary>
    private async Task<HashSet<string>> GetExistingEvaluationIdsAsync()
    {
        var evaluationIds = await _storageService.GetAllEvaluationIdsAsync();
        return evaluationIds.ToHashSet();
    }

    /// <summary>
    ///     Unified discovery method that can operate in different modes based on options.
    ///     Supports: single URL debug, golden URLs testing, or full production discovery.
    ///     Supports parallel processing with configurable degree of parallelism.
    /// </summary>
    public async Task<DiscoveryResult> DiscoverAsync(DiscoveryOptions options,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Starting document crawl - Mode: {Mode}, Parallelism: {Parallelism}",
            GetCrawlModeDescription(options), GetParallelismDescription(options));

        // Determine which URLs to crawl
        var urlsToCrawl = await DetermineUrlsToCrawlAsync(options, cancellationToken);

        // Save debug output if requested
        if (options.DebugMode)
        {
            await SaveDebugUrlListWithPagesAsync(urlsToCrawl, new Dictionary<string, List<int>>());
        }

        var result = new DiscoveryResult
        {
            TotalUrlsDiscovered = urlsToCrawl.Length,
            StartTime = _clock.UtcNow.DateTime
        };

        // Choose crawling strategy based on parallelism setting
        if (options.MaxDegreeOfParallelism <= 1)
            // Sequential processing (original behavior)
            await CrawlSequentiallyAsync(urlsToCrawl, options, result, cancellationToken);
        else
            // Parallel processing
            await CrawlInParallelAsync(urlsToCrawl, options, result, cancellationToken);

        result.EndTime = _clock.UtcNow.DateTime;

        // Detect deletions: compare discovered IDs vs existing state files
        // Skip in metadata-only mode: we're not doing a full crawl so deletion detection would give false positives
        if (!options.MetadataOnly)
            await DetectAndMarkDeletionsAsync(result);
        
        PrintCrawlSummary(result);

        return result;
    }

    /// <summary>
    ///     Determine which URLs to crawl based on options.
    /// </summary>
    private Task<string[]> DetermineUrlsToCrawlAsync(DiscoveryOptions options, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(options.SingleUrl))
        {
            _logger.LogInformation("Debug mode: Crawling single URL");
            return Task.FromResult(new[] { options.SingleUrl });
        }

        if (options.UseGoldenUrls)
        {
            _logger.LogInformation("Using golden URLs for testing ({Count} documents)", GoldenSeedUrls.Length);
            return Task.FromResult(GoldenSeedUrls);
        }

        _logger.LogInformation("Discovering all evaluation URLs...");
        return DiscoverAllEvaluationUrlsAsync(options.MaxPages, options.DebugMode, cancellationToken).ContinueWith(t =>
        {
            _logger.LogInformation("Found {Count} URLs to crawl", t.Result.Length);
            return t.Result;
        }, cancellationToken);
    }

    private string GetParallelismDescription(DiscoveryOptions options)
    {
        return options.MaxDegreeOfParallelism switch
        {
            <= 0 => "Sequential (no parallelism)",
            1 => "Sequential (1 at a time)",
            _ => $"{options.MaxDegreeOfParallelism} concurrent operations"
        };
    }

    /// <summary>
    ///     Sequential crawling - processes URLs one at a time.
    /// </summary>
    private async Task CrawlSequentiallyAsync(
        string[] urlsToCrawl,
        DiscoveryOptions options,
        DiscoveryResult result,
        CancellationToken cancellationToken)
    {
        foreach (var url in urlsToCrawl)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Crawl cancelled by user");
                break;
            }

            await ProcessSingleUrlAsync(url, options, result);

            // Rate limiting between requests
            if (options.DelayBetweenRequests > 0) await Task.Delay(options.DelayBetweenRequests, cancellationToken);
        }
    }

    /// <summary>
    ///     Parallel crawling with controlled concurrency using Parallel.ForEachAsync.
    /// </summary>
    private async Task CrawlInParallelAsync(
        string[] urlsToCrawl,
        DiscoveryOptions options,
        DiscoveryResult result,
        CancellationToken cancellationToken)
    {
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = options.MaxDegreeOfParallelism,
            CancellationToken = cancellationToken
        };

        // Thread-safe progress tracking
        var processedCount = 0;
        var totalCount = urlsToCrawl.Length;

        try
        {
            await Parallel.ForEachAsync(urlsToCrawl, parallelOptions, async (url, ct) =>
            {
                await ProcessSingleUrlAsync(url, options, result);

                // Thread-safe progress update
                var current = Interlocked.Increment(ref processedCount);
                if (current % 10 == 0 || current == totalCount)
                    _logger.LogInformation("Progress: {Current}/{Total} URLs processed ({Percentage:F1}%)",
                        current, totalCount, current * 100.0 / totalCount);

                // Rate limiting (reduced in parallel mode to avoid overwhelming)
                if (options.DelayBetweenRequests > 0)
                {
                    var adjustedDelay = options.DelayBetweenRequests / options.MaxDegreeOfParallelism;
                    await Task.Delay(adjustedDelay, ct);
                }
            });
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Crawl cancelled by user");
        }
    }

    /// <summary>
    ///     Process a single URL - thread-safe for parallel execution.
    ///     Now includes change detection to skip unchanged documents.
    /// </summary>
    private async Task ProcessSingleUrlAsync(string url, DiscoveryOptions options, DiscoveryResult result)
    {
        try
        {
            _logger.LogDebug("Processing URL: {Url}", url);
            
            // Extract evaluation ID from URL
            var evaluationId = ExtractResourceId(url);
            
            // Check existing state for change detection (if enabled)
            IngestionState? existingState = null;
            if (options.SkipUnchanged)
            {
                existingState = await LoadIngestionStateAsync(evaluationId);
            }
            
            // Quick crawl to get content hash
            var document = await CrawlPageAsync(url, options.BaseUrl);
            if (document == null)
            {
                lock (result.SkippedUrls)
                {
                    result.SkippedUrls.Add(url);
                }
                _logger.LogDebug("Skipped {Url} (not a policy document)", url);
                return;
            }
            
            // Metadata-only mode: update metadata fields without resetting pipeline timestamps
            if (options.MetadataOnly)
            {
                var stateToUpdate = existingState ?? await LoadIngestionStateAsync(evaluationId);
                if (stateToUpdate != null)
                {
                    stateToUpdate.Title = document.Title;
                    stateToUpdate.AdditionalInfo = document.AdditionalInfo;
                    stateToUpdate.SourceUrl = document.SourceUrl;
                    stateToUpdate.ResearchType = document.ResearchType;
                    stateToUpdate.CompletionYear = document.CompletionYear;
                    stateToUpdate.Departments = document.Departments;
                    stateToUpdate.Chapter = document.Chapter;
                    stateToUpdate.ContentHash = document.ContentHash;
                    stateToUpdate.Language = document.Language;
                    stateToUpdate.CrawledAt = document.CrawledAt;
                    // Only clear IndexedAt so sync picks up the updated metadata
                    // IngestedAt, ExtractedAt, GeneratedAt are preserved → no PDF re-processing
                    stateToUpdate.IndexedAt = null;
                    await SaveIngestionStateAsync(stateToUpdate, document);
                    _logger.LogInformation("Updated metadata: {Title}", document.Title);
                }
                else
                {
                    // New evaluation with no prior state: save normally
                    await SaveCrawledDocumentStructuredAsync(document);
                    _logger.LogInformation("New evaluation (metadata-only): {Title}", document.Title);
                }

                lock (result.SuccessfulDocuments) { result.SuccessfulDocuments.Add(document); }
                return;
            }

            // Change detection logic (only if enabled)
            if (options.SkipUnchanged && existingState != null)
            {
                if (existingState.ContentHash == document.ContentHash)
                {
                    // Content unchanged - skip all processing
                    lock (result.UnchangedDocuments)
                    {
                        result.UnchangedDocuments.Add(evaluationId);
                    }
                    _logger.LogInformation("Unchanged (skipping): {Title}", document.Title);
                    return;
                }
                else
                {
                    // Content changed - update metadata and reset all stage timestamps to force full reprocessing
                    existingState.ContentHash = document.ContentHash;
                    // Update discovery metadata
                    existingState.Title = document.Title;
                    existingState.AdditionalInfo = document.AdditionalInfo;
                    existingState.SourceUrl = document.SourceUrl;
                    existingState.ResearchType = document.ResearchType;
                    existingState.CompletionYear = document.CompletionYear;
                    existingState.Departments = document.Departments;
                    existingState.Chapter = document.Chapter;
                    existingState.Language = document.Language;
                    existingState.CrawledAt = document.CrawledAt;
                    existingState.ParsedAt = document.ParsedAt;
                    // Reset stage timestamps to null (not yet processed)
                    existingState.IngestedAt = null;
                    existingState.ExtractedAt = null;
                    existingState.GeneratedAt = null;
                    existingState.IndexedAt = null;
                    await SaveIngestionStateAsync(existingState, document);
                    
                    lock (result.UpdatedDocuments)
                    {
                        result.UpdatedDocuments.Add(evaluationId);
                    }
                    _logger.LogInformation("Changed (reprocessing all stages): {Title}", document.Title);
                }
            }
            else if (options.SkipUnchanged && existingState == null)
            {
                // New document
                lock (result.NewDocuments)
                {
                    result.NewDocuments.Add(evaluationId);
                }
                _logger.LogInformation("New: {Title}", document.Title);
            }
            else
            {
                // Force-full mode - process everything without state checking
                _logger.LogDebug("Processing (force-full): {Title}", document.Title);
            }
            
            // Save document for processing
            await SaveCrawledDocumentStructuredAsync(document);

            // Thread-safe list operation
            lock (result.SuccessfulDocuments)
            {
                result.SuccessfulDocuments.Add(document);
            }

            _logger.LogInformation("Successfully processed: {Title}", document.Title);
        }
        catch (Exception ex)
        {
            lock (result.FailedUrls)
            {
                result.FailedUrls.Add(url);
            }

            _logger.LogError(ex, "Failed to process URL: {Url}", url);
        }
    }

    /// <summary>
    ///     Detect evaluaties that were deleted from the website and mark them.
    ///     Includes triple safety checks to prevent accidental mass deletions.
    /// </summary>
    private async Task DetectAndMarkDeletionsAsync(DiscoveryResult result)
    {
        try
        {
            // Get all discovered evaluation IDs
            var discoveredIds = result.SuccessfulDocuments
                .Select(d => d.Id)
                .Concat(result.UnchangedDocuments)
                .ToHashSet();
            
            // Get all existing evaluation IDs (from state files)
            var existingIds = await GetExistingEvaluationIdsAsync();
            
            // Find deletions
            var deletedIds = existingIds.Except(discoveredIds).ToList();
            
            if (!deletedIds.Any())
            {
                _logger.LogInformation("No deleted evaluaties detected");
                return;
            }
            
            _logger.LogWarning("Detected {Count} potential deletions - running safety checks", deletedIds.Count);
            
            // SAFETY CHECKS - Triple validation before marking deletions
            var discoveryRate = discoveredIds.Count / (double)existingIds.Count;
            var deletionRate = deletedIds.Count / (double)existingIds.Count;
            var failureRate = result.FailedUrls.Count / (double)result.TotalUrlsDiscovered;
            
            // Safety Check 1: Minimum discovery threshold (must find at least 80% of existing evaluations)
            if (discoveryRate < 0.80)
            {
                var errorMessage = $"SAFETY ABORT: Only discovered {discoveredIds.Count} of {existingIds.Count} evaluations ({discoveryRate:P1}). " +
                    $"Minimum required: 80%. Would delete {deletedIds.Count} evaluations. " +
                    $"This likely indicates a website outage or crawl failure. Aborting discovery stage.";
                
                _logger.LogCritical("🛑 {ErrorMessage}", errorMessage);
                result.SafetyChecksFailed = true;
                result.SafetyFailureReason = $"Discovery rate too low: {discoveryRate:P1}";
                
                throw new InvalidOperationException(errorMessage);
            }
            
            // Safety Check 2: Maximum deletion threshold (never delete more than 10% in one run)
            if (deletionRate > 0.10)
            {
                var errorMessage = $"SAFETY ABORT: Would delete {deletedIds.Count} of {existingIds.Count} evaluations ({deletionRate:P1}). " +
                    $"Maximum allowed: 10%. This likely indicates a crawl pagination issue or website restructuring. " +
                    $"Aborting discovery stage.";
                
                _logger.LogCritical("🛑 {ErrorMessage}", errorMessage);
                result.SafetyChecksFailed = true;
                result.SafetyFailureReason = $"Deletion rate too high: {deletionRate:P1}";
                
                throw new InvalidOperationException(errorMessage);
            }
            
            // Safety Check 3: Failure rate threshold (high failure rate indicates problems)
            if (failureRate > 0.15)
            {
                var errorMessage = $"SAFETY ABORT: High failure rate ({failureRate:P1}). " +
                    $"{result.FailedUrls.Count} of {result.TotalUrlsDiscovered} URLs failed. " +
                    $"Would delete {deletedIds.Count} evaluations. Discovery appears unhealthy. Aborting discovery stage.";
                
                _logger.LogCritical("🛑 {ErrorMessage}", errorMessage);
                result.SafetyChecksFailed = true;
                result.SafetyFailureReason = $"Failure rate too high: {failureRate:P1}";
                
                throw new InvalidOperationException(errorMessage);
            }
            
            // All safety checks passed - proceed with marking deletions
            _logger.LogWarning(
                "✅ Safety checks passed (discovery: {DiscoveryRate:P1}, deletion: {DeletionRate:P1}, failures: {FailureRate:P1}). " +
                "Proceeding to mark {Count} evaluaties as deleted",
                discoveryRate, deletionRate, failureRate, deletedIds.Count);
            
            // Mark as deleted
            foreach (var deletedId in deletedIds)
            {
                var state = await LoadIngestionStateAsync(deletedId);
                if (state != null && !state.DeletedAt.HasValue)
                {
                    state.DeletedAt = _clock.UtcNow.DateTime;
                    // For deletions, we don't update artifact IDs, just mark as deleted
                    // Use empty document to satisfy signature
                    var emptyDoc = new CrawledDocument { Id = deletedId, Artifacts = Array.Empty<Artifact>() };
                    await SaveIngestionStateAsync(state, emptyDoc);
                    
                    result.MarkedForDeletion.Add(deletedId);
                    _logger.LogWarning("Marked as deleted: {Id} (removed from website)", deletedId);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Re-throw safety check failures to abort discovery
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error detecting deletions - aborting discovery");
            throw;
        }
    }

    private string GetCrawlModeDescription(DiscoveryOptions options)
    {
        if (!string.IsNullOrEmpty(options.SingleUrl))
            return "Single URL (debug)";
        if (options.UseGoldenUrls)
            return $"Golden URLs ({GoldenSeedUrls.Length} documents)";
        return "Full discovery (all documents)";
    }

    private void PrintCrawlSummary(DiscoveryResult result)
    {
        var duration = result.EndTime - result.StartTime;

        _logger.LogInformation(
            "Crawl Summary - Duration: {DurationMinutes:F1}min, URLs discovered: {DiscoveredCount}, " +
            "New: {NewCount}, Updated: {UpdatedCount}, Unchanged: {UnchangedCount}, Marked for deletion: {DeletedCount}, " +
            "Skipped: {SkippedCount}, Failed: {FailedCount}",
            duration.TotalMinutes, 
            result.TotalUrlsDiscovered,
            result.NewDocuments.Count,
            result.UpdatedDocuments.Count,
            result.UnchangedDocuments.Count,
            result.MarkedForDeletion.Count,
            result.SkippedUrls.Count, 
            result.FailedUrls.Count);

        if (result.FailedUrls.Any())
            _logger.LogWarning("Failed URLs: {FailedUrls}", string.Join(", ", result.FailedUrls));
    }

    private async Task<string[]> DiscoverAllEvaluationUrlsAsync(int maxPages = 0, bool debugMode = false, CancellationToken cancellationToken = default)
    {
        // Use sorted URL to ensure consistent ordering across requests
        const string baseListingUrl = "https://evaluaties.rijksfinancien.nl/beleidsevaluatie/onderzoek?sort=asc&order=Titel";
        var allUrls = new List<string>(); // Changed from HashSet to List - collect all, deduplicate later
        var urlToPages = new Dictionary<string, List<int>>(); // Track which pages each URL appears on
        var pageNumber = 0; // Start at 0 since the website uses 0-based pagination
        var hasMorePages = true;
        var effectiveMaxPages = maxPages <= 0 ? int.MaxValue : maxPages;

        _logger.LogInformation("Discovering evaluaties with sorted pagination (max pages: {MaxPages})", 
            maxPages <= 0 ? "unlimited" : maxPages.ToString());

        try
        {
            while (hasMorePages && pageNumber < effectiveMaxPages)
            {
                // Check for cancellation at the start of each iteration
                cancellationToken.ThrowIfCancellationRequested();
                
                try
                {
                    _logger.LogDebug("Discovering page {PageNumber}", pageNumber);
                    var pageUrl = $"{baseListingUrl}&page={pageNumber}";

                    var response = await _httpClient.GetAsync(pageUrl, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    var pageContent = await response.Content.ReadAsStringAsync();

                    if (string.IsNullOrEmpty(pageContent))
                    {
                        _logger.LogWarning("No content found on page {PageNumber}, stopping discovery", pageNumber);
                        break;
                    }

                    var pageUrls = ExtractEvaluationUrlsFromContent(pageContent).ToList();

                    if (debugMode)
                    {
                        await SaveDebugPageContentAsync(pageNumber, pageContent, pageUrls);
                    }

                    if (!pageUrls.Any())
                    {
                        _logger.LogInformation("No evaluation URLs found on page {PageNumber}, stopping pagination",
                            pageNumber);
                        hasMorePages = false;
                        break;
                    }

                    // Add all URLs from this page without deduplication
                    foreach (var url in pageUrls)
                    {
                        if (!urlToPages.ContainsKey(url))
                        {
                            urlToPages[url] = new List<int>();
                        }
                        urlToPages[url].Add(pageNumber);
                    }
                    allUrls.AddRange(pageUrls);
                    
                    _logger.LogInformation("Page {PageNumber}: extracted {Extracted} links (total collected: {Total})", 
                        pageNumber, pageUrls.Count, allUrls.Count);

                    pageNumber++;
                    await Task.Delay(500, cancellationToken); // Be respectful
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process page {PageNumber}", pageNumber);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Discovery cancelled by user at page {PageNumber}", pageNumber);
            throw; // Re-throw to discard partial results
        }

        // Deduplicate at the end to get final unique count
        var uniqueUrls = allUrls.Distinct().ToArray();
        _logger.LogInformation("Discovery completed: {Total} total links collected, {Unique} unique URLs found", 
            allUrls.Count, uniqueUrls.Length);
        
        // Save debug info if requested
        if (debugMode)
        {
            await SaveDebugUrlListWithPagesAsync(uniqueUrls, urlToPages);
            await SaveDebugDuplicatesWithPagesAsync(allUrls, uniqueUrls, urlToPages);
        }
        
        return uniqueUrls;
    }

    private async Task SaveDebugUrlListWithPagesAsync(string[] urls, Dictionary<string, List<int>> urlToPages)
    {
        try
        {
            var timestamp = _clock.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss");
            
            // Save unique URLs
            var uniqueDebugPath = $"debug/discovery-unique-{timestamp}.txt";
            var uniqueContent = new StringBuilder();
            uniqueContent.AppendLine($"# Discovery Debug Output - Unique URLs - {_clock.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
            uniqueContent.AppendLine($"# Total Unique URLs: {urls.Length}");
            uniqueContent.AppendLine($"# ================================\n");
            
            foreach (var url in urls.OrderBy(u => u))
            {
                uniqueContent.AppendLine(url);
            }
            
            var uniqueBytes = Encoding.UTF8.GetBytes(uniqueContent.ToString());
            await _storageService.SaveBytesAsync(uniqueDebugPath, uniqueBytes);
            
            _logger.LogInformation("Debug: Saved unique URL list to {Path} ({Count} URLs)", uniqueDebugPath, urls.Length);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save debug URL list");
        }
    }

    private async Task SaveDebugDuplicatesWithPagesAsync(List<string> allUrls, string[] uniqueUrls, Dictionary<string, List<int>> urlToPages)
    {
        try
        {
            var timestamp = _clock.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss");
            var duplicatesDebugPath = $"debug/discovery-duplicates-{timestamp}.txt";
            
            // Find duplicates by checking which URLs appear on multiple pages
            var duplicates = urlToPages
                .Where(kvp => kvp.Value.Count > 1)
                .OrderByDescending(kvp => kvp.Value.Count)
                .ThenBy(kvp => kvp.Key)
                .ToList();
            
            var duplicateContent = new StringBuilder();
            duplicateContent.AppendLine($"# Discovery Debug Output - Duplicates - {_clock.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
            duplicateContent.AppendLine($"# Total URLs collected: {allUrls.Count}");
            duplicateContent.AppendLine($"# Unique URLs: {uniqueUrls.Length}");
            duplicateContent.AppendLine($"# Duplicate URLs: {duplicates.Count}");
            duplicateContent.AppendLine($"# Total duplicate instances: {allUrls.Count - uniqueUrls.Length}");
            duplicateContent.AppendLine($"# ================================\n");
            
            if (!duplicates.Any())
            {
                duplicateContent.AppendLine("No duplicates found!");
            }
            else
            {
                foreach (var kvp in duplicates)
                {
                    var pages = string.Join(", ", kvp.Value.OrderBy(p => p));
                    duplicateContent.AppendLine($"{kvp.Key}");
                    duplicateContent.AppendLine($"  → Found on pages: {pages} ({kvp.Value.Count} times)\n");
                }
            }
            
            var duplicateBytes = Encoding.UTF8.GetBytes(duplicateContent.ToString());
            await _storageService.SaveBytesAsync(duplicatesDebugPath, duplicateBytes);
            
            _logger.LogInformation("Debug: Saved duplicates list to {Path} ({Count} duplicate URLs)", 
                duplicatesDebugPath, duplicates.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save debug duplicates list");
        }
    }

    private async Task SaveDebugPageContentAsync(int pageNumber, string content, IEnumerable<string> extractedUrls)
    {
        try
        {
            var timestamp = _clock.UtcNow.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var debugPath = $"debug/page-{pageNumber}-{timestamp}.txt";
            
            var debugContent = new StringBuilder();
            debugContent.AppendLine($"# Page {pageNumber} Debug - {_clock.UtcNow:yyyy-MM-dd HH:mm:ss.fff} UTC");
            debugContent.AppendLine($"# Extracted URLs: {extractedUrls.Count()}");
            debugContent.AppendLine($"# ================================\n");
            debugContent.AppendLine("## Extracted URLs:");
            foreach (var url in extractedUrls)
            {
                debugContent.AppendLine(url);
            }
            debugContent.AppendLine("\n## Raw HTML Content:");
            debugContent.AppendLine(content);
            
            var bytes = Encoding.UTF8.GetBytes(debugContent.ToString());
            await _storageService.SaveBytesAsync(debugPath, bytes);
            
            _logger.LogDebug("Debug: Saved page {PageNumber} content to {Path}", pageNumber, debugPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save debug page content for page {PageNumber}", pageNumber);
        }
    }

    private static IEnumerable<string> ExtractEvaluationUrlsFromContent(string content)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(content);
        
        // Strategy 1: Extract from first column of table rows (title column)
        var titleLinks = doc.DocumentNode.SelectNodes("//table//tbody/tr/td[1]/a[@href]");
        
        if (titleLinks != null && titleLinks.Any())
        {
            var rawHrefs = titleLinks.Select(link => link.GetAttributeValue("href", "")).ToList();
            var nonEmpty = rawHrefs.Where(href => !string.IsNullOrEmpty(href)).ToList();
            var normalized = nonEmpty.Select(href => href.StartsWith("http") 
                    ? href 
                    : $"https://evaluaties.rijksfinancien.nl{href}").ToList();
            var filtered = normalized.Where(fullUrl => fullUrl.Contains("beleidsevaluatie/onderzoek/")
                            && !fullUrl.Contains("?")).ToList(); // Exclude pagination links
            var distinct = filtered.Distinct().ToList();
            
            return distinct;
        }
        
        // Fallback: Improved regex that excludes query parameters
        var pattern = @"href=[""']([^""']*/beleidsevaluatie/onderzoek/[a-z0-9\-]+)[""']";
        var matches = Regex.Matches(content, pattern, RegexOptions.IgnoreCase);
        
        return matches
            .Select(m => m.Groups[1].Value)
            .Where(href => !string.IsNullOrEmpty(href))
            .Select(href => href.StartsWith("http") 
                ? href 
                : $"https://evaluaties.rijksfinancien.nl{href}")
            .Distinct()
            .ToList();
    }

    /// <summary>
    ///     Decodes HTTP response bytes to a string with correct encoding.
    ///     Checks Content-Type header and meta charset first. If UTF-8 decoding
    ///     produces replacement characters (U+FFFD), retries with Windows-1252 —
    ///     this fixes diacritics (ë, ï, etc.) on sites that declare UTF-8 but
    ///     serve legacy Windows-1252 bytes for older content.
    /// </summary>
    private static string DecodeContent(byte[] bytes, HttpResponseMessage response)
    {
        const char replacementChar = '\uFFFD';

        // 1. Try declared charset from Content-Type header
        var charSet = response.Content.Headers.ContentType?.CharSet;
        if (!string.IsNullOrEmpty(charSet))
        {
            try
            {
                var declared = Encoding.GetEncoding(charSet).GetString(bytes);
                if (!declared.Contains(replacementChar)) return declared;
            }
            catch { }
        }

        // 2. Scan first 4 KB for meta charset (always ASCII, safe to read as ASCII)
        var preview = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        var match = Regex.Match(preview, @"charset=['""]?([^'""\s;>]+)", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            try
            {
                var meta = Encoding.GetEncoding(match.Groups[1].Value).GetString(bytes);
                if (!meta.Contains(replacementChar)) return meta;
            }
            catch { }
        }

        // 3. Try UTF-8; if it produces replacement chars fall back to Windows-1252
        var utf8 = Encoding.UTF8.GetString(bytes);
        if (!utf8.Contains(replacementChar)) return utf8;

        // Windows-1252 maps every byte 0x00-0xFF so never produces replacement chars
        return Encoding.GetEncoding("windows-1252").GetString(bytes);
    }

    private async Task<CrawledDocument?> CrawlPageAsync(string url, string baseUrl)
    {
        try
        {
            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var bytes = await response.Content.ReadAsByteArrayAsync();
            var content = DecodeContent(bytes, response);
            var doc = new HtmlDocument();
            doc.LoadHtml(content);

            // Extract title using multiple strategies
            var title = ExtractTitle(content, doc);

            // Extract aanvullende informatie section (this is the actual meaningful content)
            var aanvullendeInformatie = ExtractAanvullendeInformatie(content, doc);

            // Extract structured metadata
            var structuredData = ExtractStructuredData(content, doc);

            // Discover linked artifacts (PDFs, documents)
            var artifacts = await DiscoverLinkedArtifactsAsync(content, url);

            // Check if this looks like a policy document based on title and structured data
            if (!IsRelevantPolicyDocument(title, structuredData))
            {
                _logger.LogDebug("Skipping {Url} - not a policy document", url);
                return null;
            }

            var resourceId = ExtractResourceId(url);
            
            // Compute hash from structured data only (not raw HTML to avoid CSS/markup changes)
            var contentHash = ComputeStructuredContentHash(
                title,
                structuredData.GetValueOrDefault("status"),
                structuredData.GetValueOrDefault("soort"),
                structuredData.GetValueOrDefault("departementen"),
                structuredData.GetValueOrDefault("afronding"),
                structuredData.GetValueOrDefault("hoofdstuk"),
                aanvullendeInformatie,
                artifacts.ToArray());

            return new CrawledDocument
            {
                Id = resourceId,
                Title = title,
                AdditionalInfo = aanvullendeInformatie,
                SourceUrl = url,
                ContentHash = contentHash,
                CrawledAt = _clock.UtcNow.DateTime,
                ParsedAt = _clock.UtcNow.DateTime,
                Language = "nl",

                // Flattened searchable fields from structured data
                Status = structuredData.GetValueOrDefault("status"),
                ResearchType = structuredData.GetValueOrDefault("soort"),
                CompletionYear = ParseYear(structuredData.GetValueOrDefault("afronding")),
                Departments = structuredData.GetValueOrDefault("departementen"),
                Chapter = structuredData.GetValueOrDefault("hoofdstuk"),

                // Arrays for faceting
                Artifacts = artifacts.Select(a => new Artifact
                {
                    Name = a.Name,
                    Url = a.Uri,
                    ContentType = a.ContentType
                }).ToArray()
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing page {Url}", url);
            return null;
        }
    }

    private string ExtractTitle(string html, HtmlDocument doc)
    {
        // Priority 1: h1.page-title with itemprop="name" - this is the clean document title
        var h1PageTitleMatch = Regex.Match(html, @"<h1[^>]*class=['""][^'""]*page-title[^'""]*['""][^>]*>([^<]+)</h1>",
            RegexOptions.IgnoreCase);
        if (h1PageTitleMatch.Success) return HtmlEntity.DeEntitize(h1PageTitleMatch.Groups[1].Value.Trim());

        // Priority 2: Any h1 element - typically the main document heading
        var h1Match = Regex.Match(html, @"<h1[^>]*>([^<]+)</h1>", RegexOptions.IgnoreCase);
        if (h1Match.Success) return HtmlEntity.DeEntitize(h1Match.Groups[1].Value.Trim());

        // Priority 3: Fallback to HtmlAgilityPack for h1
        try
        {
            var h1Node = doc.DocumentNode.SelectSingleNode("//h1[@class='page-title']") ??
                         doc.DocumentNode.SelectSingleNode("//h1");
            if (h1Node != null && !string.IsNullOrWhiteSpace(h1Node.InnerText))
                return HtmlEntity.DeEntitize(h1Node.InnerText).Trim();
        }
        catch
        {
            // Continue with fallback
        }

        // Last resort: Extract from <title> tag but clean it up
        var titleMatch = Regex.Match(html, @"<title[^>]*>([^<]+)</title>", RegexOptions.IgnoreCase);
        if (titleMatch.Success)
        {
            var title = HtmlEntity.DeEntitize(titleMatch.Groups[1].Value.Trim());
            // Remove the "| Ministerie van Financiën" suffix if present
            title = Regex.Replace(title, @"\s*\|\s*Ministerie van.*$", "", RegexOptions.IgnoreCase);
            if (!string.IsNullOrEmpty(title))
                return title;
        }

        return "Untitled Policy Document";
    }

    private string? ExtractAanvullendeInformatie(string html, HtmlDocument doc)
    {
        try
        {
            // Use regex to extract content between "Aanvullende informatie" heading and the next closing div or heading
            var match = Regex.Match(html,
                @"<h2[^>]*>Aanvullende informatie</h2>\s*([^<]*(?:<[^h][^>]*>)?[^<]*)",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            if (match.Success)
            {
                // Get the text after the heading
                var text = match.Groups[1].Value;
                // Clean HTML entities and tags
                text = Regex.Replace(text, @"<[^>]+>", " ");
                text = HtmlEntity.DeEntitize(text);
                text = Regex.Replace(text, @"\s+", " ").Trim();

                if (!string.IsNullOrWhiteSpace(text) && text.Length > 30) return text;
            }

            // Alternative: Try HtmlAgilityPack approach - get parent div content
            var headingNode = doc.DocumentNode.SelectSingleNode("//h2[contains(text(), 'Aanvullende informatie')]");
            if (headingNode != null)
            {
                var parentDiv = headingNode.ParentNode;
                if (parentDiv != null)
                {
                    var fullText = HtmlEntity.DeEntitize(parentDiv.InnerText?.Trim() ?? "");
                    // Remove the heading itself
                    fullText = Regex.Replace(fullText, @"Aanvullende informatie\s*", "", RegexOptions.IgnoreCase);
                    fullText = Regex.Replace(fullText, @"\s+", " ").Trim();

                    if (!string.IsNullOrWhiteSpace(fullText) && fullText.Length > 30) return fullText;
                }
            }
        }
        catch
        {
            // Return null if extraction fails
        }

        return null;
    }

    private Dictionary<string, string> ExtractStructuredData(string html, HtmlDocument doc)
    {
        var data = new Dictionary<string, string>();

        // Extract policy-specific structured data using regex patterns
        var policyPatterns = new Dictionary<string, string>
        {
            ["status"] = @"Status:\s*([^<\n\r]+)",
            ["departementen"] = @"Departement[en]*:\s*([^<\n\r]+)",
            ["soort"] = @"Soort:\s*([^<\n\r]+)",
            ["afronding"] = @"Afronding:\s*([^<\n\r]+)",
            ["hoofdstuk"] = @"Hoofdstuk:\s*([^<\n\r]+)"
        };

        foreach (var pattern in policyPatterns)
        {
            var match = Regex.Match(html, pattern.Value, RegexOptions.IgnoreCase);
            if (match.Success)
            {
                var value = HtmlEntity.DeEntitize(match.Groups[1].Value.Trim());
                if (!string.IsNullOrEmpty(value)) data[pattern.Key] = value;
            }
        }

        // Extract definition list data (dt/dd pairs) - often contains useful policy metadata
        try
        {
            var infoNodes = doc.DocumentNode.SelectNodes("//dt") ?? new HtmlNodeCollection(null);
            foreach (var dt in infoNodes)
            {
                var dd = dt.NextSibling;
                while (dd != null && dd.Name != "dd")
                    dd = dd.NextSibling;

                if (dd != null)
                {
                    var key = HtmlEntity.DeEntitize(dt.InnerText?.Trim() ?? "").ToLowerInvariant();
                    var value = HtmlEntity.DeEntitize(dd.InnerText?.Trim() ?? "");

                    // Only keep relevant policy-related keys
                    if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value) && IsRelevantMetadataKey(key))
                    {
                        var cleanKey = key.Replace(":", "").Replace(" ", "_").Replace("/", "_");
                        data[cleanKey] = value;
                    }
                }
            }
        }
        catch
        {
            // Continue even if structured data extraction fails
        }

        return data;
    }

    private bool IsRelevantMetadataKey(string key)
    {
        // Only keep policy-relevant metadata, skip technical/UI stuff
        var relevantKeywords = new[]
        {
            "status", "soort", "afronding", "departement", "hoofdstuk",
            "aankondiging", "taakopdracht", "rapport", "publicatie",
            "kenmerk", "datum", "auteur", "contact"
        };

        var irrelevantKeywords = new[]
        {
            "mobile", "viewport", "handheld", "charset", "http-equiv",
            "og:", "twitter:", "fb:", "theme", "color"
        };

        var lowerKey = key.ToLowerInvariant();

        // Exclude irrelevant
        if (irrelevantKeywords.Any(k => lowerKey.Contains(k)))
            return false;

        // Include relevant
        return relevantKeywords.Any(k => lowerKey.Contains(k));
    }

    private Task<List<DiscoveredArtifact>> DiscoverLinkedArtifactsAsync(string html, string baseUrl)
    {
        var artifacts = new List<DiscoveredArtifact>();

        try
        {
            // First, try to extract artifacts from structured metadata sections (dt/dd pairs)
            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            var dtNodes = doc.DocumentNode.SelectNodes("//dt");
            if (dtNodes != null)
                foreach (var dt in dtNodes)
                {
                    var label = HtmlEntity.DeEntitize(dt.InnerText?.Trim() ?? "").Replace(":", "").Trim();

                    // Skip empty labels
                    if (string.IsNullOrWhiteSpace(label))
                        continue;

                    var dd = dt.NextSibling;
                    while (dd != null && dd.Name != "dd")
                        dd = dd.NextSibling;

                    if (dd != null)
                    {
                        // Look for links in the dd element
                        var links = dd.SelectNodes(".//a[@href]");
                        if (links != null)
                            foreach (var link in links)
                            {
                                var href = link.GetAttributeValue("href", "");
                                // Only process document links
                                if (href.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                                    href.EndsWith(".doc", StringComparison.OrdinalIgnoreCase) ||
                                    href.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                                {
                                    var fullUrl = href.StartsWith("http")
                                        ? href
                                        : new Uri(new Uri(baseUrl), href).ToString();

                                    artifacts.Add(new DiscoveredArtifact
                                    {
                                        Id = GenerateArtifactId(fullUrl),
                                        Name = label, // Use whatever the label text is from the HTML
                                        Uri = fullUrl,
                                        ContentType = DetermineContentType(href)
                                    });
                                }
                            }
                    }
                }

            // Fallback: Extract PDF links using regex (for artifacts not in structured sections)
            var pdfMatches = Regex.Matches(html, @"href=['""]([^'""]*\.pdf[^'""]*)['""]", RegexOptions.IgnoreCase);

            foreach (var match in pdfMatches.Cast<Match>())
            {
                var href = match.Groups[1].Value;
                var fullUrl = href.StartsWith("http") ? href : new Uri(new Uri(baseUrl), href).ToString();

                // Skip if already added from structured data
                if (artifacts.Any(a => a.Uri == fullUrl))
                    continue;

                // Extract link text for better identification
                var linkText = ExtractLinkText(html, href);

                var artifact = new DiscoveredArtifact
                {
                    Id = GenerateArtifactId(fullUrl),
                    Name = linkText,
                    Uri = fullUrl,
                    ContentType = "application/pdf"
                };

                artifacts.Add(artifact);
            }

            // Also look for other document types
            var docPatterns = new Dictionary<string, string>
            {
                [@"href=['""]([^'""]*\.docx?[^'""]*)['""]"] = "application/msword",
                [@"href=['""]([^'""]*\.xlsx?[^'""]*)['""]"] = "application/excel",
                [@"href=['""]([^'""]*\.pptx?[^'""]*)['""]"] = "application/powerpoint"
            };

            foreach (var pattern in docPatterns)
            {
                var matches = Regex.Matches(html, pattern.Key, RegexOptions.IgnoreCase);
                foreach (var match in matches.Cast<Match>())
                {
                    var href = match.Groups[1].Value;
                    var fullUrl = href.StartsWith("http") ? href : new Uri(new Uri(baseUrl), href).ToString();

                    // Skip if already added
                    if (artifacts.Any(a => a.Uri == fullUrl))
                        continue;

                    var linkText = ExtractLinkText(html, href);

                    artifacts.Add(new DiscoveredArtifact
                    {
                        Id = GenerateArtifactId(fullUrl),
                        Name = linkText,
                        Uri = fullUrl,
                        ContentType = pattern.Value
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error discovering artifacts");
        }

        return Task.FromResult(artifacts);
    }

    private string DetermineContentType(string url)
    {
        var extension = Path.GetExtension(url).ToLowerInvariant();
        return extension switch
        {
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xls" => "application/excel",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".ppt" => "application/powerpoint",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            _ => "application/octet-stream"
        };
    }

    private string ExtractLinkText(string html, string href)
    {
        var pattern = $@"<a[^>]*href=['""]?{Regex.Escape(href)}['""]?[^>]*>([^<]*)</a>";
        var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
        if (match.Success && !string.IsNullOrWhiteSpace(match.Groups[1].Value))
            return HtmlEntity.DeEntitize(match.Groups[1].Value.Trim());

        // Fallback to filename
        var fileName = Path.GetFileNameWithoutExtension(new Uri(href, UriKind.RelativeOrAbsolute).AbsolutePath);
        return string.IsNullOrEmpty(fileName) ? "Linked Document" : fileName;
    }

    private string GenerateArtifactId(string url)
    {
        var fileName = Path.GetFileNameWithoutExtension(new Uri(url).AbsolutePath);
        return GenerateId(fileName);
    }

    private string GenerateId(string input)
    {
        if (string.IsNullOrEmpty(input))
            return Guid.NewGuid().ToString();

        // URL decode first to handle %XX encoded characters
        var decoded = Uri.UnescapeDataString(input);
        
        // Replace common special characters with readable alternatives
        decoded = decoded
            .Replace(" ", "-")
            .Replace("_", "-")
            .Replace("/", "-")
            .Replace("\\", "-")
            .Replace(".", "-")
            .Replace("&", "and")
            .Replace("+", "plus");
        
        // Remove all characters that aren't alphanumeric, dash, underscore, or equals
        // (Azure Search allows: letters, digits, _, -, =)
        decoded = Regex.Replace(decoded, "[^a-zA-Z0-9_\\-=]", "");
        
        // Clean up consecutive dashes and lowercase
        decoded = Regex.Replace(decoded, "-+", "-").Trim('-').ToLowerInvariant();
        
        return string.IsNullOrEmpty(decoded) ? Guid.NewGuid().ToString() : decoded;
    }

    private string? ExtractYear(Dictionary<string, string> structuredData)
    {
        // Try to extract year from afronding field
        if (structuredData.TryGetValue("afronding", out var afronding))
        {
            var yearMatch = Regex.Match(afronding, @"\b(20\d{2})\b");
            if (yearMatch.Success)
                return yearMatch.Groups[1].Value;
        }

        // Try to extract from parsed_at or other date fields
        foreach (var field in structuredData.Values)
        {
            var yearMatch = Regex.Match(field, @"\b(20\d{2})\b");
            if (yearMatch.Success)
                return yearMatch.Groups[1].Value;
        }

        return null;
    }

    private bool IsRelevantPolicyDocument(string title, Dictionary<string, string> structuredData)
    {
        var keywords = new[]
        {
            "beleid", "evaluatie", "rapport", "onderzoek", "ibo", "doorlichting"
        };

        var titleLower = title.ToLowerInvariant();

        // Check title for keywords
        if (keywords.Any(k => titleLower.Contains(k)))
            return true;

        // Check if it has the typical policy document structure (status, soort, etc.)
        if (structuredData.ContainsKey("status") || structuredData.ContainsKey("soort"))
            return true;

        return false;
    }

    private static string ExtractResourceId(string url)
    {
        var segment = new Uri(url).Segments.LastOrDefault()?.TrimEnd('/') ?? Guid.NewGuid().ToString();
        
        // Decode URL encoding first (e.g., %20 -> space, %02 -> control char)
        segment = Uri.UnescapeDataString(segment);
        
        // Replace common special characters with readable alternatives before cleanup
        segment = segment
            .Replace(" ", "-")
            .Replace("_", "-")
            .Replace("&", "and")
            .Replace("+", "plus");
        
        // Azure Search document keys can only contain: letters, digits, underscore (_), dash (-), or equal sign (=)
        // Remove all invalid characters
        segment = Regex.Replace(segment, @"[^a-zA-Z0-9_\-=]", "-");
        
        // Remove consecutive dashes
        segment = Regex.Replace(segment, @"-+", "-");
        
        // Trim dashes from start/end and lowercase
        segment = segment.Trim('-').ToLowerInvariant();
        
        return string.IsNullOrEmpty(segment) ? Guid.NewGuid().ToString() : segment;
    }

    private static string ComputeStructuredContentHash(
        string title,
        string? status,
        string? researchType,
        string? departments,
        string? completionYear,
        string? chapter,
        string? additionalInfo,
        DiscoveredArtifact[] artifacts)
    {
        // Build normalized string from only meaningful structured data
        // Changes to HTML/CSS won't affect this hash
        var sb = new StringBuilder();
        sb.AppendLine($"TITLE:{title}");
        sb.AppendLine($"STATUS:{status ?? ""}");
        sb.AppendLine($"TYPE:{researchType ?? ""}");
        sb.AppendLine($"DEPARTMENTS:{departments ?? ""}");
        sb.AppendLine($"YEAR:{completionYear ?? ""}");
        sb.AppendLine($"CHAPTER:{chapter ?? ""}");
        sb.AppendLine($"INFO:{additionalInfo ?? ""}");
        
        // Include artifacts (URL and name - changes if PDFs added/removed/renamed)
        foreach (var artifact in artifacts.OrderBy(a => a.Uri))
        {
            sb.AppendLine($"ARTIFACT:{artifact.Name}|{artifact.Uri}");
        }
        
        var normalizedContent = sb.ToString();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedContent)));
    }

    private async Task SaveCrawledDocumentAsync(CrawledDocument document)
    {
        await SaveCrawledDocumentStructuredAsync(document);
    }

    private async Task SaveCrawledDocumentStructuredAsync(CrawledDocument document)
    {
        try
        {
            // Create initial state for this evaluation with all stage timestamps set to MinValue
            var state = new IngestionState
            {
                EvaluationId = document.Id,
                ContentHash = document.ContentHash,
                // Discovery metadata
                Title = document.Title,
                AdditionalInfo = document.AdditionalInfo,
                SourceUrl = document.SourceUrl,
                ResearchType = document.ResearchType,
                CompletionYear = document.CompletionYear,
                Departments = document.Departments,
                Chapter = document.Chapter,
                Language = document.Language,
                CrawledAt = document.CrawledAt,
                ParsedAt = document.ParsedAt,
                // Artifacts
                ArtifactUrls = document.Artifacts.Select(a => a.Url).ToList(),
                Status = document.Status,
                // Stage timestamps - all null for new evaluations (not yet processed)
                IngestedAt = null,
                ExtractedAt = null,
                GeneratedAt = null,
                IndexedAt = null
            };

            // Save state (artifact IDs will be populated)
            await SaveIngestionStateAsync(state, document);

            _logger.LogInformation("Stored evaluation discovery: {Title} ({ArtifactCount} artifacts)",
                document.Title, document.Artifacts.Length);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error storing evaluation discovery: {Title}", document.Title);
        }
    }


    private static string GetArtifactFileName(string url, int index)
    {
        try
        {
            var uri = new Uri(url);
            var fileName = Path.GetFileName(uri.LocalPath);

            // If no filename in URL, create one based on index and extension
            if (string.IsNullOrEmpty(fileName) || !Path.HasExtension(fileName))
            {
                var extension = url.ToLowerInvariant().Contains(".pdf") ? ".pdf" : ".doc";
                fileName = $"artifact-{index:00}{extension}";
            }

            // Sanitize filename
            var invalidChars = Path.GetInvalidFileNameChars();
            foreach (var invalidChar in invalidChars) fileName = fileName.Replace(invalidChar, '_');

            return fileName;
        }
        catch
        {
            return $"artifact-{index:00}.pdf";
        }
    }

    private static int? ParseYear(string? yearString)
    {
        if (string.IsNullOrWhiteSpace(yearString))
            return null;

        if (int.TryParse(yearString, out var year))
            return year;

        return null;
    }
}
