using System.ComponentModel;
using System.Text.Json;
using EvaluatiesConnector.Domain.Domain;
using Microsoft.ApplicationInsights;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace EvaluatiesConnector.Application.Query.SearchDocuments;

/// <summary>
///     MCP tool adapter for searching policy evaluation content.
///     Thin wrapper around SearchDocumentsExecutor - only handles MCP protocol concerns.
/// </summary>
[McpServerToolType]
public class SearchDocumentsMcpTool
{
    private readonly SearchDocumentsExecutor _executor;
    private readonly ILogger<SearchDocumentsMcpTool> _logger;
    private readonly TelemetryClient? _telemetryClient;

    public SearchDocumentsMcpTool(
        SearchDocumentsExecutor executor,
        ILogger<SearchDocumentsMcpTool> logger,
        TelemetryClient? telemetryClient = null)
    {
        _executor = executor;
        _logger = logger;
        _telemetryClient = telemetryClient;
    }

    [McpServerTool(Name = "search")]
    [Description("Search document content with optional filters.")]
    public async Task<string> SearchDocuments(
        [Description("Content search terms. Optional with filters.")]
        string? query = null,

        [Description("Results limit (1-100, default 50)")]
        int topK = 50,

        [Description("Filter by evaluation IDs")]
        string[]? evaluationIds = null,
        
        [Description("Filter by evaluation type(s)")]
        DocumentType[]? types = null,
        
        [Description("Year filter: '2020' (exact), '2018-2022' (range), '2019,2020,2023' (list), '>2030' '>=2031' '<2020' '<=2019' (comparison)")]
        string? years = null,

        [Description("Filter by ministry/department")]
        Ministry? ministry = null,

        [Description("Filter by organizations mentioned in documents")]
        string[]? organizations = null,

        CancellationToken cancellationToken = default)
    {
        try
        {
            // Validate input - query can be empty if filters are provided
            bool hasQuery = !string.IsNullOrWhiteSpace(query);
            bool hasFilters = (organizations != null && organizations.Length > 0) || 
                              (evaluationIds != null && evaluationIds.Length > 0);
            
            if (!hasQuery && !hasFilters)
                return "Error: Provide either a search query or filters (organizations, evaluationIds).";

            if (topK < 1 || topK > 100) return $"Error: topK must be between 1 and 100 (given: {topK}).";

                        _logger.LogDebug(
                "search_documents called: Query={Query}, TopK={TopK}, EvaluationIds={EvaluationIds}, Types={Types}, Years={Years}, Organizations={Organizations}",
                query, topK, 
                evaluationIds != null ? string.Join(",", evaluationIds) : "none",
                types != null ? string.Join(",", types.Select(t => t.ToString())) : "none",
                years ?? "none",
                organizations != null ? string.Join(",", organizations) : "none");

            var filterString = evaluationIds?.Length > 0 ? string.Join(",", evaluationIds) : null;

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var combinedCts =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            var searchOptions = new SearchDocumentsOptions
            {
                EvaluationFilter = filterString,
                Organizations = organizations,
                Types = types,
                Years = years,
                Ministry = ministry
            };

            // Track search operation start
            var startTime = DateTime.UtcNow;
            _telemetryClient?.TrackEvent("DocumentSearchStarted", new Dictionary<string, string>
            {
                ["Query"] = !string.IsNullOrWhiteSpace(query) ? "provided" : "empty",
                ["TopK"] = topK.ToString(),
                ["HasFilters"] = hasFilters.ToString(),
                ["Organizations"] = organizations?.Length.ToString() ?? "0",
                ["EvaluationIds"] = evaluationIds?.Length.ToString() ?? "0"
            });

            // Use wildcard if no query provided (filter-only search)
            var searchQuery = !string.IsNullOrWhiteSpace(query) ? query : "*";
            var result = await _executor.SearchAsync(searchQuery, topK, searchOptions);

            // Track search completion
            var duration = DateTime.UtcNow - startTime;
            _telemetryClient?.TrackEvent("DocumentSearchCompleted", new Dictionary<string, string>
            {
                ["ResultCount"] = result.TotalResults.ToString(),
                ["DurationMs"] = duration.TotalMilliseconds.ToString("F0"),
                ["Success"] = "true"
            });

            if (result.TotalResults == 0) return BuildNoResultsMessage(searchQuery, evaluationIds);

            return BuildResultsMessage(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in search_documents tool");
            
            // Track search error
            _telemetryClient?.TrackException(ex, new Dictionary<string, string>
            {
                ["Operation"] = "DocumentSearch",
                ["Query"] = !string.IsNullOrWhiteSpace(query) ? "provided" : "empty",
                ["TopK"] = topK.ToString()
            });
            
            return
                $"Search failed: {ex.Message}\n\nTry 'discover_evaluaties' first to find available policy evaluations.";
        }
    }

    private string BuildNoResultsMessage(string query, string[]? evaluationIds)
    {
        var resultData = new
        {
            totalResults = 0,
            message = $"Geen resultaten gevonden voor '{query}'.",
            searchCriteria = new
            {
                query,
                evaluationIds = evaluationIds ?? Array.Empty<string>()
            }
        };

        return JsonSerializer.Serialize(resultData, new JsonSerializerOptions { WriteIndented = true });
    }

    private string BuildResultsMessage(SearchDocumentsResult result)
    {
        // Build structured JSON response
        var results = result.Results.Select((r, index) => new
        {
            id = index + 1,
            content = r.Content,
            sourceUrl = r.SourceUrl,
            artifactUrl = r.ArtifactUrl,
            evaluationId = r.EvaluationId,
            evaluationTitle = r.EvaluationTitle,
            artifactName = r.ArtifactName,
            chapter = r.Chapter,
            heading = r.Heading,
            page = r.PageRange,
            type = r.ResearchType,
            status = r.Status,
            year = r.CompletionYear,
            relevanceScore = r.RerankerScore
        }).ToList();

        var resultData = new
        {
            totalResults = result.TotalResults,
            results,
            message = result.Message
        };

        return JsonSerializer.Serialize(resultData, new JsonSerializerOptions { WriteIndented = true });
    }
}
