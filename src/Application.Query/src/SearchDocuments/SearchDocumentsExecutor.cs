using EvaluatiesConnector.Domain;
using EvaluatiesConnector.Domain.Domain;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Application.Query.Common;
using EvaluatiesConnector.Infrastructure.Postgres;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Query.SearchDocuments;

/// <summary>
///     Core business logic for searching policy evaluation content using PostgreSQL
///     full-text search (Dutch), with optional filters for organizations, evaluations,
///     types, and years. Protocol-agnostic - can be used by MCP, CLI, API, or any other interface.
/// </summary>
public class SearchDocumentsExecutor
{
    private readonly DocumentChunkStore _chunkStore;
    private readonly EvaluatieMetadataStore? _metadataStore;
    private readonly ILogger<SearchDocumentsExecutor> _logger;

    public SearchDocumentsExecutor(
        DocumentChunkStore chunkStore,
        ILogger<SearchDocumentsExecutor> logger,
        EvaluatieMetadataStore? metadataStore = null)
    {
        _chunkStore = chunkStore;
        _logger = logger;
        _metadataStore = metadataStore;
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
        try
        {
            // Evaluation-id filter: explicit ids from the caller, optionally intersected
            // with the ids the ministry filter resolves to.
            var evaluationIds = ParseEvaluationFilter(options.EvaluationFilter);

            if (options.Ministry.HasValue)
            {
                var ministryIds = await ResolveEvaluationIdsByMinistryAsync(options.Ministry.Value);
                if (ministryIds.Count == 0)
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

                evaluationIds = evaluationIds == null
                    ? ministryIds.ToArray()
                    : evaluationIds.Intersect(ministryIds, StringComparer.OrdinalIgnoreCase).ToArray();

                if (evaluationIds.Length == 0)
                {
                    return new SearchDocumentsResult
                    {
                        Results = new List<EvaluatieSearchResult>(),
                        TotalResults = 0,
                        Message = "Geen evaluaties voldoen aan de combinatie van evaluatie- en ministeriefilter."
                    };
                }
            }

            // Convert DocumentType enum to display names for filter
            var typeNames = options.Types?.Select(t => t.GetDisplayName()).ToArray();

            // Parse year filter if specified
            YearFilter? yearFilter = null;
            if (!string.IsNullOrWhiteSpace(options.Years))
            {
                var parseResult = YearFilterParser.Parse(options.Years);
                if (!parseResult.IsSuccess)
                    _logger.LogWarning("Failed to parse year filter: {Error}", parseResult.ErrorMessage);
                else
                    yearFilter = parseResult.Filter;
            }

            var hits = await _chunkStore.SearchChunksAsync(
                query,
                maxResults,
                options.Organizations,
                evaluationIds,
                typeNames,
                yearFilter);

            // websearch semantics AND all terms together; a multi-word query that matches
            // nothing gets a second, more lenient pass where any term may match.
            if (hits.Count == 0 && query.Trim().Contains(' '))
            {
                var orQuery = string.Join(" OR ", query.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                _logger.LogInformation("No results for '{Query}' - retrying with OR semantics", query);
                hits = await _chunkStore.SearchChunksAsync(
                    orQuery,
                    maxResults,
                    options.Organizations,
                    evaluationIds,
                    typeNames,
                    yearFilter);
            }

            var results = hits.Select(MapHit).ToList();

            _logger.LogInformation("Direct search completed. Found {ResultCount} results", results.Count);

            return new SearchDocumentsResult
            {
                Results = results,
                Message = $"Found {results.Count} results",
                TotalResults = results.Count
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during direct search execution");
            return new SearchDocumentsResult { Message = $"Error: {ex.Message}" };
        }
    }

    private static string[]? ParseEvaluationFilter(string? evaluationFilter)
    {
        if (string.IsNullOrEmpty(evaluationFilter))
            return null;

        var ids = evaluationFilter
            .Split(',')
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrEmpty(p))
            .ToArray();

        return ids.Length > 0 ? ids : null;
    }

    /// <summary>
    /// Resolves a ministry to the evaluationIds whose budget chapter matches it, using the
    /// evaluaties (metadata) table. Matches multi-chapter and short-variant chapter strings
    /// via the ministry's chapter match term. Falls back to an empty list when no metadata
    /// store is wired, which yields an empty search result.
    /// </summary>
    private async Task<List<string>> ResolveEvaluationIdsByMinistryAsync(Ministry ministry)
    {
        if (_metadataStore == null)
        {
            _logger.LogWarning("No metadata store wired - ministry filter cannot be resolved");
            return new List<string>();
        }

        var ids = await _metadataStore.ResolveIdsByChapterAsync(ministry.GetChapterMatchTerm());

        _logger.LogInformation(
            "Ministry {Ministry} resolved to {Count} evaluationIds via metadata table",
            ministry.GetDisplayName(), ids.Count);
        return ids;
    }

    private static EvaluatieSearchResult MapHit(ChunkSearchHit hit)
    {
        var chunk = hit.Chunk;
        return new EvaluatieSearchResult
        {
            Content = chunk.ContentChunk,
            Title = chunk.EvaluationTitle,
            ChunkId = chunk.ChunkId,
            SourceUrl = chunk.SourceUrl,
            ArtifactUrl = chunk.ArtifactUrl,
            PageNumbers = chunk.PageNumbers.ToList(),
            Organizations = chunk.Organizations,
            Locations = chunk.Locations,
            Persons = chunk.Persons,
            Dates = chunk.Dates,
            ResearchType = chunk.ResearchType ?? string.Empty,
            EvaluationId = chunk.EvaluationId,
            EvaluationTitle = chunk.EvaluationTitle,
            Status = chunk.Status ?? string.Empty,
            ArtifactName = chunk.ArtifactName,
            Section = chunk.Section ?? string.Empty,
            Heading = chunk.Heading ?? string.Empty,
            SemanticRole = chunk.SemanticRole ?? string.Empty,
            Departments = chunk.Departments ?? string.Empty,
            CompletionYear = chunk.CompletionYear,
            Chapter = chunk.Chapter ?? string.Empty,
            ChunkIndex = chunk.ChunkIndex,
            SemanticElements = chunk.ElementsForIndex,
            ParsedDocumentUrl = chunk.ParsedDocumentUrl,
            Score = hit.Score,
            RerankerScore = null
        };
    }
}
