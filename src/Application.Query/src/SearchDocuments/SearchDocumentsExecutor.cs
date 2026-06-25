using System.Collections;
using System.Text.Json;
using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using EvaluatiesConnector.Domain;
using EvaluatiesConnector.Domain.Domain;
using EvaluatiesConnector.Application.Query.Common;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Query.SearchDocuments;

/// <summary>
///     Core business logic for searching policy evaluation content using Azure AI Search.
///     Uses semantic search with optional filters for organizations, evaluations, types, and years.
///     Protocol-agnostic - can be used by MCP, CLI, API, or any other interface.
/// </summary>
public class SearchDocumentsExecutor
{
    // Sentinel returned by the ministry-filter builder when the ministry resolves to
    // zero evaluaties: the search must then return no results (not fall back to a broad search).
    private const string NoMinistryMatchSentinel = "__NO_MINISTRY_MATCH__";

    private readonly SearchClient _searchClient;
    private readonly SearchClient? _evaluatiesClient;
    private readonly ILogger<SearchDocumentsExecutor> _logger;

    public SearchDocumentsExecutor(
        SearchClient searchClient,
        ILogger<SearchDocumentsExecutor> logger,
        SearchClient? evaluatiesClient = null)
    {
        _searchClient = searchClient;
        _logger = logger;
        _evaluatiesClient = evaluatiesClient;
    }

    public async Task<SearchDocumentsResult> SearchAsync(string query, int maxResults = 5, SearchDocumentsOptions? options = null)
    {
        options ??= new SearchDocumentsOptions();
        
        _logger.LogInformation(
            "Executing search: Query='{Query}', MaxResults={MaxResults}, EvaluationFilter={EvaluationFilter}, Organizations={Organizations}",
            query, maxResults, options.EvaluationFilter ?? "none", 
            options.Organizations != null ? string.Join(",", options.Organizations) : "none");

        return await DirectSearchAsync(query, maxResults, options);
    }

    public async Task<SearchDocumentsResult> SearchAsync(string query, int maxResults, string? evaluationFilter)
    {
        return await SearchAsync(query, maxResults, new SearchDocumentsOptions { EvaluationFilter = evaluationFilter });
    }

    private async Task<SearchDocumentsResult> DirectSearchAsync(string query, int maxResults, SearchDocumentsOptions options)
    {
        _logger.LogInformation("Using direct search with OData filter for organizations");

        try
        {
            var searchOptions = new SearchOptions
            {
                Size = maxResults,
                IncludeTotalCount = false,
                QueryType = SearchQueryType.Semantic,
                SearchMode = SearchMode.Any,
                SemanticSearch = new SemanticSearchOptions
                {
                    SemanticConfigurationName = "semantic-config",
                    QueryCaption = new QueryCaption(QueryCaptionType.Extractive),
                    QueryAnswer = new QueryAnswer(QueryAnswerType.Extractive)
                }
            };

            // Build OData filter for organizations
            var filterParts = new List<string>();
            if (options.Organizations?.Length > 0)
            {
                var orgFilter = BuildOrganizationsFilter(options.Organizations);
                filterParts.Add(orgFilter);
            }

            // Add policy filter if specified
            if (!string.IsNullOrEmpty(options.EvaluationFilter))
            {
                var policies = options.EvaluationFilter.Split(',').Select(p => p.Trim()).Where(p => !string.IsNullOrEmpty(p)).ToArray();
                if (policies.Length > 0)
                {
                    var policyFilter = BuildPolicyFilter(policies);
                    filterParts.Add(policyFilter);
                }
            }

            // Add type filter if specified
            if (options.Types?.Length > 0)
            {
                // Convert DocumentType enum to display names for filter
                var typeNames = options.Types.Select(t => t.GetDisplayName()).ToArray();
                var typeFilter = BuildTypeFilter(typeNames);
                filterParts.Add(typeFilter);
            }

            // Add year filter if specified
            if (!string.IsNullOrWhiteSpace(options.Years))
            {
                var yearFilter = BuildYearFilterFromString(options.Years);
                if (!string.IsNullOrEmpty(yearFilter))
                {
                    filterParts.Add(yearFilter);
                }
            }

            // Add ministry filter if specified
            if (options.Ministry.HasValue)
            {
                var ministryFilter = await BuildMinistryFilterAsync(options.Ministry.Value);
                if (ministryFilter == NoMinistryMatchSentinel)
                {
                    _logger.LogInformation(
                        "Ministry {Ministry} matched no evaluaties - returning empty result",
                        options.Ministry.Value.GetDisplayName());
                    return new SearchDocumentsResult
                    {
                        Results = new List<EvaluatieSearchResult>(),
                        TotalResults = 0,
                        Message = $"Geen evaluaties gevonden voor ministerie {options.Ministry.Value.GetDisplayName()}."
                    };
                }
                filterParts.Add(ministryFilter);
            }

            if (filterParts.Count > 0)
            {
                searchOptions.Filter = string.Join(" and ", filterParts);
                _logger.LogDebug("OData filter: {Filter}", searchOptions.Filter);
            }

            searchOptions.Select.Add("chunkId");
            searchOptions.Select.Add("contentChunk");
            searchOptions.Select.Add("title");
            searchOptions.Select.Add("sourceUrl");
            searchOptions.Select.Add("artifactUrl");
            searchOptions.Select.Add("pageNumbers");
            searchOptions.Select.Add("organizations");
            searchOptions.Select.Add("locations");
            searchOptions.Select.Add("persons");
            searchOptions.Select.Add("dates");
            searchOptions.Select.Add("researchType");
            searchOptions.Select.Add("evaluationId");
            searchOptions.Select.Add("evaluationTitle");
            searchOptions.Select.Add("status");
            searchOptions.Select.Add("artifactName");
            searchOptions.Select.Add("section");
            searchOptions.Select.Add("heading");
            searchOptions.Select.Add("semanticRole");
            searchOptions.Select.Add("departments");
            searchOptions.Select.Add("completionYear");
            searchOptions.Select.Add("chapter");
            searchOptions.Select.Add("chunkIndex");
            searchOptions.Select.Add("semanticElements");
            searchOptions.Select.Add("parsedDocumentUrl");

            var response = await _searchClient.SearchAsync<SearchDocument>(query, searchOptions);
            var results = new List<EvaluatieSearchResult>();

            await foreach (var result in response.Value.GetResultsAsync())
            {
                results.Add(MapSearchDocument(result));
            }

            _logger.LogInformation("Direct search completed. Found {ResultCount} results", results.Count);

            return new SearchDocumentsResult
            {
                Results = results,
                Message = $"Found {results.Count} results with organization filter",
                TotalResults = results.Count
            };
        }
        catch (RequestFailedException ex)
        {
            _logger.LogError(ex, "Direct search request failed. Status: {Status}, ErrorCode: {ErrorCode}",
                ex.Status, ex.ErrorCode);
            return new SearchDocumentsResult { Message = $"Search failed: {ex.Message}" };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during direct search execution");
            return new SearchDocumentsResult { Message = $"Error: {ex.Message}" };
        }
    }

    private string BuildOrganizationsFilter(string[] organizations)
    {
        // Use simple equality filter with lowercase normalizer for case-insensitive matching
        var conditions = new List<string>();
        
        foreach (var org in organizations)
        {
            var escaped = org.Replace("'", "''").ToLower();
            conditions.Add($"organizations/any(o: o eq '{escaped}')");
        }
        
        return string.Join(" or ", conditions);
    }

    private string BuildPolicyFilter(string[] evaluationIds)
    {
        // Use search.in() for single-value field filtering
        var escapedIds = evaluationIds.Select(p => p.Replace("'", "''")).ToArray();
        var idList = string.Join("|", escapedIds);
        return $"search.in(evaluationId, '{idList}', '|')";
    }

    private string BuildTypeFilter(string[] types)
    {
        // Build OData 'search.in' expression for research types
        var escapedTypes = types.Select(t => t.Replace("'", "''")).ToArray();
        var typeList = string.Join("|", escapedTypes);
        return $"search.in(researchType, '{typeList}', '|')";
    }

    private string BuildYearFilterFromString(string years)
    {
        // Parse years string using shared parser
        var parseResult = YearFilterParser.Parse(years);
        
        if (!parseResult.IsSuccess || parseResult.Filter == null)
        {
            _logger.LogWarning("Failed to parse year filter: {Error}", parseResult.ErrorMessage);
            return string.Empty;
        }
        
        var yearFilter = parseResult.Filter;
        
        // Build OData filter expression based on filter type
        return yearFilter.Type switch
        {
            YearFilterType.Exact => $"completionYear eq {yearFilter.SingleYear}",
            YearFilterType.List => 
                $"({string.Join(" or ", yearFilter.Years.Select(y => $"completionYear eq {y}"))})",
            YearFilterType.Range => 
                $"(completionYear ge {yearFilter.RangeStart} and completionYear le {yearFilter.RangeEnd})",
            YearFilterType.Comparison => yearFilter.Operator switch
            {
                ">" => $"completionYear gt {yearFilter.ComparisonValue}",
                ">=" => $"completionYear ge {yearFilter.ComparisonValue}",
                "<" => $"completionYear lt {yearFilter.ComparisonValue}",
                "<=" => $"completionYear le {yearFilter.ComparisonValue}",
                _ => string.Empty
            },
            _ => string.Empty
        };
    }

    /// <summary>
    /// Builds the ministry filter for the documents index.
    /// The documents index 'chapter' field is filterable but NOT searchable, so we cannot use
    /// search.ismatch (contains) on it directly - and a plain 'chapter eq' misses every evaluatie
    /// whose chapter lists multiple ministries in one string (common for interdepartmental IBOs).
    /// Instead we resolve the ministry to the set of matching evaluationIds via the evaluaties
    /// (metadata) index - where 'chapter' IS searchable - then filter documents by those ids.
    /// Falls back to the legacy exact 'chapter eq' only when no metadata client is wired.
    /// </summary>
    private async Task<string> BuildMinistryFilterAsync(Ministry ministry)
    {
        if (_evaluatiesClient == null)
        {
            // Legacy fallback (no metadata client available): exact chapter match.
            var chapterValue = ministry.GetDisplayName().Replace("'", "''");
            return $"chapter eq '{chapterValue}'";
        }

        var ids = await ResolveEvaluationIdsByMinistryAsync(ministry);
        if (ids.Count == 0)
            return NoMinistryMatchSentinel;

        var escapedIds = ids.Select(id => id.Replace("'", "''"));
        return $"search.in(evaluationId, '{string.Join("|", escapedIds)}', '|')";
    }

    /// <summary>
    /// Resolves a ministry to the evaluationIds whose budget chapter matches it, using the
    /// evaluaties (metadata) index where 'chapter' is searchable. Matches multi-chapter and
    /// short-variant chapter strings via the ministry's chapter match term.
    /// </summary>
    private async Task<List<string>> ResolveEvaluationIdsByMinistryAsync(Ministry ministry)
    {
        var matchTerm = ministry.GetChapterMatchTerm().Replace("'", "''").Replace("\"", "\\\"");
        var searchOptions = new SearchOptions
        {
            Size = 1000,
            IncludeTotalCount = false,
            Filter = $"search.ismatch('\"{matchTerm}\"', 'chapter', 'full', 'any')"
        };
        searchOptions.Select.Add("id");

        var ids = new List<string>();
        var response = await _evaluatiesClient!.SearchAsync<SearchDocument>("*", searchOptions);
        await foreach (var result in response.Value.GetResultsAsync())
        {
            if (result.Document.TryGetValue("id", out var idObj))
            {
                var id = idObj?.ToString();
                if (!string.IsNullOrEmpty(id))
                    ids.Add(id);
            }
        }

        _logger.LogInformation(
            "Ministry {Ministry} resolved to {Count} evaluationIds via metadata index",
            ministry.GetDisplayName(), ids.Count);
        return ids;
    }

    private EvaluatieSearchResult MapSearchDocument(SearchResult<SearchDocument> result)
    {
        var doc = result.Document;
        return new EvaluatieSearchResult
        {
            Content = GetDocValue(doc, "contentChunk"),
            Title = GetDocValue(doc, "title"),
            ChunkId = GetDocValue(doc, "chunkId"),
            SourceUrl = GetDocValue(doc, "sourceUrl"),
            ArtifactUrl = GetDocValue(doc, "artifactUrl"),
            PageNumbers = GetDocIntArray(doc, "pageNumbers"),
            Organizations = GetDocStringArray(doc, "organizations"),
            Locations = GetDocStringArray(doc, "locations"),
            Persons = GetDocStringArray(doc, "persons"),
            Dates = GetDocStringArray(doc, "dates"),
            ResearchType = GetDocValue(doc, "researchType"),
            EvaluationId = GetDocValue(doc, "evaluationId"),
            EvaluationTitle = GetDocValue(doc, "evaluationTitle"),
            Status = GetDocValue(doc, "status"),
            ArtifactName = GetDocValue(doc, "artifactName"),
            Section = GetDocValue(doc, "section"),
            Heading = GetDocValue(doc, "heading"),
            SemanticRole = GetDocValue(doc, "semanticRole"),
            Departments = GetDocValue(doc, "departments"),
            CompletionYear = GetDocNullableInt(doc, "completionYear"),
            Chapter = GetDocValue(doc, "chapter"),
            ChunkIndex = GetDocInt(doc, "chunkIndex"),
            SemanticElements = GetDocStringArray(doc, "semanticElements"),
            ParsedDocumentUrl = GetDocValue(doc, "parsedDocumentUrl"),
            Score = (float)(result.Score ?? 0.0),
            RerankerScore = (float?)(result.SemanticSearch?.RerankerScore)
        };
    }

    private string GetDocValue(SearchDocument doc, string key)
    {
        return doc.TryGetValue(key, out var value) ? value?.ToString() ?? "" : "";
    }

    private int GetDocInt(SearchDocument doc, string key)
    {
        if (doc.TryGetValue(key, out var value))
        {
            if (value is int i) return i;
            if (int.TryParse(value?.ToString(), out var parsed)) return parsed;
        }
        return 0;
    }

    private int? GetDocNullableInt(SearchDocument doc, string key)
    {
        if (doc.TryGetValue(key, out var value) && value != null)
        {
            if (value is int i) return i;
            if (int.TryParse(value?.ToString(), out var parsed)) return parsed;
        }
        return null;
    }

    private List<int> GetDocIntArray(SearchDocument doc, string key)
    {
        if (doc.TryGetValue(key, out var value) && value is IEnumerable enumerable and not string)
        {
            var result = new List<int>();
            foreach (var item in enumerable)
            {
                if (item is int i) result.Add(i);
                else if (int.TryParse(item?.ToString(), out var parsed)) result.Add(parsed);
            }
            return result;
        }
        return new List<int>();
    }

    private List<string> GetDocStringArray(SearchDocument doc, string key)
    {
        if (doc.TryGetValue(key, out var value) && value is IEnumerable enumerable and not string)
        {
            var result = new List<string>();
            foreach (var item in enumerable)
            {
                var str = item?.ToString();
                if (!string.IsNullOrWhiteSpace(str))
                    result.Add(str);
            }
            return result;
        }
        return new List<string>();
    }
}
