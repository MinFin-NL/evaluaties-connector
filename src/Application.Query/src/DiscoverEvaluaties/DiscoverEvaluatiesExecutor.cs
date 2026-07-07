using EvaluatiesConnector.Domain;
using EvaluatiesConnector.Domain.Domain;
using EvaluatiesConnector.Application.Query.Common;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Postgres;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Query.DiscoverEvaluaties;

/// <summary>
///     Core business logic for discovering policy evaluations by metadata.
///     Uses hybrid search (pgvector + Dutch full-text) for semantic discovery.
///     Protocol-agnostic - can be used by MCP, CLI, API, or any other interface.
/// </summary>
public class DiscoverEvaluatiesExecutor
{
    private readonly ILogger<DiscoverEvaluatiesExecutor> _logger;
    private readonly EvaluatieMetadataStore _metadataStore;
    private readonly DocumentChunkStore _chunkStore;
    private readonly OpenAIEmbeddingService _embeddingService;

    public DiscoverEvaluatiesExecutor(
        EvaluatieMetadataStore metadataStore,
        DocumentChunkStore chunkStore,
        OpenAIEmbeddingService embeddingService,
        ILogger<DiscoverEvaluatiesExecutor> logger)
    {
        _metadataStore = metadataStore;
        _chunkStore = chunkStore;
        _embeddingService = embeddingService;
        _logger = logger;
    }

    public async Task<DiscoverEvaluatiesResult> DiscoverAsync(
        DiscoverEvaluatiesOptions options,
        CancellationToken cancellationToken = default)
    {
        // Parse and validate years
        YearFilter? yearFilter = null;
        if (!string.IsNullOrWhiteSpace(options.Years))
        {
            var parseResult = YearFilterParser.Parse(options.Years);
            if (!parseResult.IsSuccess)
                return new DiscoverEvaluatiesResult
                {
                    ErrorMessage = parseResult.ErrorMessage
                };
            yearFilter = parseResult.Filter;
            _logger.LogInformation("Parsed year filter: Type={Type}, Value={Value}",
                yearFilter?.Type, options.Years);
        }

        try
        {
            _logger.LogInformation(
                "Discovering evaluaties: Query={Query}, Types={Types}, Statuses={Statuses}, Years={Years}, Ministry={Ministry}",
                options.Query,
                options.Types != null ? string.Join(",", options.Types) : null,
                options.Statuses != null ? string.Join(",", options.Statuses) : null,
                options.Years,
                options.Ministry?.GetDisplayName());

            // Generate embedding once if query provided (reused for both searches)
            float[]? embedding = null;
            if (!string.IsNullOrWhiteSpace(options.Query))
            {
                try
                {
                    _logger.LogDebug("Generating embedding for query: {Query}", options.Query);
                    embedding = await _embeddingService.GenerateEmbeddingAsync(
                        options.Query,
                        cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Failed to generate embedding, falling back to keyword search only");
                }
            }

            // Execute searches (parallel when query provided with embedding)
            List<EvaluatieMetadata> metadataMatches;
            HashSet<string> contentMatchedEvaluationIds;

            bool hasQuery = !string.IsNullOrWhiteSpace(options.Query);
            bool hasOrganizationsFilter = options.Organizations != null && options.Organizations.Length > 0;

            if (hasQuery && embedding != null)
            {
                // Parallel search: metadata AND content
                var metadataTask = SearchMetadataAsync(
                    options.Query!,
                    embedding,
                    options.Types,
                    options.Statuses,
                    yearFilter,
                    options.Ministry,
                    cancellationToken);
                var contentTask = _chunkStore.SearchEvaluationIdsAsync(
                    options.Query!,
                    embedding,
                    options.Organizations,
                    ct: cancellationToken);

                await Task.WhenAll(metadataTask, contentTask);

                metadataMatches = await metadataTask;
                contentMatchedEvaluationIds = await contentTask;

                _logger.LogInformation(
                    "Search completed: {MetadataCount} metadata matches, {ContentCount} content-matched documents",
                    metadataMatches.Count,
                    contentMatchedEvaluationIds.Count);
            }
            else if (!hasQuery && hasOrganizationsFilter)
            {
                // Filter-only search: search documents by organizations filter without text query
                _logger.LogInformation(
                    "Performing filter-only search by organizations: {Organizations}",
                    string.Join(", ", options.Organizations!));

                metadataMatches = new List<EvaluatieMetadata>();
                contentMatchedEvaluationIds = await _chunkStore.GetEvaluationIdsByOrganizationsAsync(
                    options.Organizations!,
                    cancellationToken);

                _logger.LogInformation(
                    "Filter-only search completed: {ContentCount} documents matched by organizations filter",
                    contentMatchedEvaluationIds.Count);
            }
            else
            {
                // No query and no filter (or embedding failed) - search metadata only
                var searchText = hasQuery ? options.Query! : "*";
                metadataMatches = await SearchMetadataAsync(
                    searchText,
                    null,
                    options.Types,
                    options.Statuses,
                    yearFilter,
                    options.Ministry,
                    cancellationToken);
                contentMatchedEvaluationIds = new HashSet<string>();

                _logger.LogInformation(
                    "Search completed (metadata only): {Count} matches",
                    metadataMatches.Count);
            }

            // Merge results: find content-only matches
            var metadataMatchedIds = new HashSet<string>(
                metadataMatches.Select(m => m.Id),
                StringComparer.OrdinalIgnoreCase);

            var contentOnlyIds = contentMatchedEvaluationIds
                .Where(id => !metadataMatchedIds.Contains(id))
                .ToList();

            // Fetch metadata for content-only matches
            List<EvaluatieMetadata> contentOnlyMatches = new();
            if (contentOnlyIds.Count > 0)
            {
                _logger.LogDebug(
                    "Fetching metadata for {Count} documents that matched only via content",
                    contentOnlyIds.Count);
                contentOnlyMatches = await _metadataStore.GetByIdsAsync(
                    contentOnlyIds,
                    cancellationToken);
            }

            // Combine all results
            var allResults = metadataMatches.Concat(contentOnlyMatches).ToList();

            if (contentOnlyMatches.Count > 0)
            {
                _logger.LogInformation(
                    "Merged results: {MetadataOnly} metadata-only, {ContentOnly} content-only, {Total} total before filters",
                    metadataMatches.Count,
                    contentOnlyMatches.Count,
                    allResults.Count);
            }

            // Apply client-side filters to all results to ensure ministry and year comparison filters work
            // Server-side SQL filters handle types, statuses, and basic year filters
            // Client-side filters handle ministry exact match and year comparison operators
            _logger.LogInformation(
                "Applying client-side filters to {Count} total results",
                allResults.Count);

            var filteredResults = ApplyFilters(
                allResults,
                options.Types,
                options.Statuses,
                yearFilter,
                options.Ministry);

            // Collapse duplicate records for the same evaluation. A subset of evaluations was
            // seeded from a secondary source under a "local-database-" id alongside the portal
            // record with the canonical slug id, producing two near-identical hits. Prefer the
            // portal record (canonical id, has parsed content) and drop the seed twin.
            var dedupedResults = Deduplicate(filteredResults);

            if (dedupedResults.Count != filteredResults.Count)
            {
                _logger.LogInformation(
                    "Deduplicated {Before} -> {After} results (collapsed seed/portal twins)",
                    filteredResults.Count, dedupedResults.Count);
            }

            _logger.LogInformation(
                "Discovery completed. Found {Count} evaluaties",
                dedupedResults.Count);

            return new DiscoverEvaluatiesResult
            {
                Evaluaties = dedupedResults,
                TotalCount = dedupedResults.Count
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during evaluaties discovery");
            return new DiscoverEvaluatiesResult
            {
                ErrorMessage = $"Search failed: {ex.Message}"
            };
        }
    }

    /// <summary>
    /// Search the evaluaties (metadata) table using hybrid search with SQL filters.
    /// </summary>
    private async Task<List<EvaluatieMetadata>> SearchMetadataAsync(
        string searchText,
        float[]? embedding,
        DocumentType[]? types,
        DocumentStatus[]? statuses,
        YearFilter? yearFilter,
        Ministry? ministry,
        CancellationToken cancellationToken)
    {
        var statusValues = statuses?.Select(s => s.GetDisplayName()).ToArray();
        var typeValues = types?.Select(t => t.GetDisplayName()).ToArray();

        // Ministry filter - contains-match on the chapter field. Some evaluaties list
        // multiple chapters in one string, so equality would miss them. We match on the
        // budget-chapter term (e.g. "IX Financiën") rather than the full display name so
        // short variants ("IX Financiën" vs "IX Financiën en Nationale Schuld") and
        // multi-chapter strings are all matched.
        var chapterTerm = ministry?.GetChapterMatchTerm();

        var results = await _metadataStore.SearchAsync(
            searchText,
            embedding,
            statusValues,
            typeValues,
            yearFilter,
            chapterTerm,
            limit: 1000,
            ct: cancellationToken);

        _logger.LogInformation("Metadata search returned {Count} results (after server-side filtering)", results.Count);

        // Filter-only fallback for enumeration queries.
        // A hybrid (keyword + vector) search only returns documents that *match the query*;
        // the structured filters merely restrict the candidate set. So a conceptual query
        // ("fiscaliteit") whose literal token isn't in the sparse metadata text - and whose
        // vector neighbours are empty when the metadata table has no embeddings - yields 0,
        // even though dozens of documents satisfy the year/ministry/type filter. In that case
        // re-run as a pure filter enumeration so "which evaluations match <filters>" stays
        // complete instead of collapsing onto the year-unfiltered content search.
        var hasFilters = statusValues is { Length: > 0 } || typeValues is { Length: > 0 } ||
                         yearFilter != null || !string.IsNullOrEmpty(chapterTerm);
        if (results.Count == 0 && hasFilters && searchText != "*")
        {
            _logger.LogInformation(
                "Metadata search returned 0 with filters present - falling back to filter-only enumeration");

            results = await _metadataStore.SearchAsync(
                "*",
                null,
                statusValues,
                typeValues,
                yearFilter,
                chapterTerm,
                limit: 1000,
                ct: cancellationToken);

            _logger.LogInformation("Filter-only fallback returned {Count} results", results.Count);
        }

        return results;
    }

    // Records seeded from the secondary source carry this id prefix in front of the
    // canonical portal slug (e.g. "local-database-ibo-huursector" vs "ibo-huursector").
    private const string SeedIdPrefix = "local-database-";

    /// <summary>
    /// Collapse duplicate records that refer to the same evaluation.
    /// Two records describe the same evaluation when their ids match after stripping the
    /// secondary-source prefix. The portal record (canonical id, parsed documents/artifacts)
    /// is preferred over the seed twin. Records without a twin are returned unchanged, so the
    /// many seed-only evaluations that have no portal counterpart are never dropped.
    /// </summary>
    private static List<EvaluatieMetadata> Deduplicate(IEnumerable<EvaluatieMetadata> results)
    {
        static string CanonicalKey(EvaluatieMetadata m)
        {
            var id = m.Id ?? string.Empty;
            if (id.StartsWith(SeedIdPrefix, StringComparison.OrdinalIgnoreCase))
                id = id[SeedIdPrefix.Length..];
            return id.ToLowerInvariant();
        }

        static bool IsSeedRecord(EvaluatieMetadata m) =>
            (m.Id ?? string.Empty).StartsWith(SeedIdPrefix, StringComparison.OrdinalIgnoreCase);

        return results
            .GroupBy(CanonicalKey)
            .Select(group => group
                // Prefer the portal record over the seed twin, then the richer record.
                .OrderBy(m => IsSeedRecord(m) ? 1 : 0)
                .ThenByDescending(m => m.ParsedDocumentUrls?.Count ?? 0)
                .ThenByDescending(m => m.Artifacts?.Count ?? 0)
                .First())
            .ToList();
    }

    /// <summary>
    /// Apply filters to metadata results (client-side).
    /// Used only for content-only matches that weren't filtered by metadata search.
    /// Filters: types, statuses, years, ministry.
    /// </summary>
    private List<EvaluatieMetadata> ApplyFilters(
        List<EvaluatieMetadata> results,
        DocumentType[]? types,
        DocumentStatus[]? statuses,
        YearFilter? yearFilter,
        Ministry? ministry)
    {
        var filtered = results.AsEnumerable();

        // Type filter
        if (types != null && types.Length > 0)
        {
            var allowedTypes = types.Select(t => t.GetDisplayName()).ToHashSet();
            filtered = filtered.Where(r =>
                r.ResearchType != null && allowedTypes.Contains(r.ResearchType));
        }

        // Status filter
        if (statuses != null && statuses.Length > 0)
        {
            var allowedStatuses = statuses.Select(s => s.GetDisplayName()).ToHashSet();
            filtered = filtered.Where(r =>
                r.Status != null && allowedStatuses.Contains(r.Status));
        }

        // Year filter
        if (yearFilter != null)
        {
            filtered = filtered.Where(r =>
                r.CompletionYear.HasValue && yearFilter.Matches(r.CompletionYear.Value));
        }

        // Ministry filter (partial matching - case-insensitive contains).
        // Use the budget-chapter match term (e.g. "IX Financiën") so it stays consistent
        // with the server-side ILIKE filter and tolerates short/multi-chapter values.
        if (ministry.HasValue)
        {
            var ministryName = ministry.Value.GetChapterMatchTerm();
            filtered = filtered.Where(r =>
                r.Chapter != null &&
                r.Chapter.Contains(ministryName, StringComparison.OrdinalIgnoreCase));
        }

        return filtered.ToList();
    }
}
