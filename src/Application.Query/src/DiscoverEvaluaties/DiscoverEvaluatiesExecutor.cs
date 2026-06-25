using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Models;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Domain;
using EvaluatiesConnector.Domain.Domain;
using EvaluatiesConnector.Application.Query.Common;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Query.DiscoverEvaluaties;

/// <summary>
///     Core business logic for discovering policy evaluations by metadata.
///     Uses hybrid search (vector + keyword) for semantic discovery.
///     Protocol-agnostic - can be used by MCP, CLI, API, or any other interface.
/// </summary>
public class DiscoverEvaluatiesExecutor
{
    private readonly ILogger<DiscoverEvaluatiesExecutor> _logger;
    private readonly SearchClient _searchClient;
    private readonly SearchClient _documentsSearchClient;
    private readonly OpenAIEmbeddingService _embeddingService;

    public DiscoverEvaluatiesExecutor(
        SearchClient evaluatiesSearchClient,
        SearchClient documentsSearchClient,
        OpenAIEmbeddingService embeddingService,
        ILogger<DiscoverEvaluatiesExecutor> logger)
    {
        _searchClient = evaluatiesSearchClient;
        _documentsSearchClient = documentsSearchClient;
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
            ReadOnlyMemory<float>? embedding = null;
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

            if (hasQuery && embedding.HasValue)
            {
                // Parallel search: metadata AND content
                var metadataTask = SearchMetadataIndexAsync(
                    options.Query!, 
                    embedding.Value,
                    options.Types,
                    options.Statuses,
                    yearFilter,
                    options.Ministry,
                    cancellationToken);
                var contentTask = SearchDocumentsForEvaluationIdsAsync(
                    options.Query!, 
                    embedding.Value,
                    options.Organizations,
                    cancellationToken);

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
                contentMatchedEvaluationIds = await SearchDocumentsByFilterOnlyAsync(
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
                metadataMatches = await SearchMetadataIndexAsync(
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
                contentOnlyMatches = await FetchMetadataByIdsAsync(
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
            // Server-side OData filters handle types, statuses, and basic year filters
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
    /// Search evaluaties index (metadata) using hybrid search with OData filters.
    /// </summary>
    private async Task<List<EvaluatieMetadata>> SearchMetadataIndexAsync(
        string searchText,
        ReadOnlyMemory<float>? embedding,
        DocumentType[]? types,
        DocumentStatus[]? statuses,
        YearFilter? yearFilter,
        Ministry? ministry,
        CancellationToken cancellationToken)
    {
        var searchOptions = new SearchOptions
        {
            Size = 1000,  // Increased from 30 since we're now filtering server-side
            IncludeTotalCount = false
        };

        // Build OData filter expression
        var filterParts = new List<string>();

        // Status filter
        if (statuses != null && statuses.Length > 0)
        {
            var statusValues = statuses.Select(s => s.GetDisplayName().Replace("'", "''")).ToArray();
            var statusList = string.Join("|", statusValues);
            filterParts.Add($"search.in(status, '{statusList}', '|')");
        }

        // Year filter
        if (yearFilter != null)
        {
            var yearFilterExpr = yearFilter.Type switch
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
                    _ => null
                },
                _ => null
            };
            
            if (yearFilterExpr != null)
            {
                filterParts.Add(yearFilterExpr);
            }
        }

        // Type filter
        if (types != null && types.Length > 0)
        {
            var typeValues = types.Select(t => t.GetDisplayName().Replace("'", "''")).ToArray();
            var typeList = string.Join("|", typeValues);
            filterParts.Add($"search.in(researchType, '{typeList}', '|')");
        }

        // Ministry filter - phrase search on chapter field (contains, not exact match).
        // Some evaluaties list multiple chapters in one string, so eq would miss them.
        // We match on the budget-chapter term (e.g. "IX Financiën") rather than the full
        // display name so short variants ("IX Financiën" vs "IX Financiën en Nationale Schuld")
        // and multi-chapter strings are all matched. NOTE: 'chapter' must be a searchable
        // field for search.ismatch to work (it is in the evaluaties index, but NOT in the
        // documents index - see SearchDocumentsExecutor for that path).
        if (ministry.HasValue)
        {
            var ministryName = ministry.Value.GetChapterMatchTerm().Replace("'", "''").Replace("\"", "\\\"");
            filterParts.Add($"search.ismatch('\"{ministryName}\"', 'chapter', 'full', 'any')");
        }

        if (filterParts.Count > 0)
        {
            searchOptions.Filter = string.Join(" and ", filterParts);
            _logger.LogInformation("Applied OData filter: {Filter}", searchOptions.Filter);
        }

        // Add vector search if embedding provided
        if (embedding.HasValue)
        {
            // KNN caps how many ranked neighbours come back. The metadata index is small
            // (~1600 docs), so a low cap would silently truncate filtered enumeration (e.g.
            // a single ministry+year cohort can exceed 50). 200 keeps results both complete
            // and semantically ranked for realistic filters, while Size=1000 bounds the total.
            var vectorQuery = new VectorizedQuery(embedding.Value.ToArray())
            {
                KNearestNeighborsCount = 200,
                Fields = { "contentVector" }
            };

            searchOptions.VectorSearch = new VectorSearchOptions
            {
                Queries = { vectorQuery }
            };

            _logger.LogDebug("Added vector search for metadata discovery");
        }

        // Select fields
        var fieldsToSelect = new[]
        {
            "id", "title", "researchType", "status", "completionYear", 
            "departments", "chapter", "sourceUrl", "additionalInfo", 
            "artifacts", "parsedDocumentUrls", "language", "indexedAt"
        };
        foreach (var field in fieldsToSelect)
        {
            searchOptions.Select.Add(field);
        }

        var response = await _searchClient.SearchAsync<AzureMetadataDocument>(
            searchText,
            searchOptions,
            cancellationToken);

        var results = new List<EvaluatieMetadata>();
        await foreach (var result in response.Value.GetResultsAsync())
        {
            results.Add(MapToEvaluatieMetadata(result.Document));
        }

        _logger.LogInformation("Metadata search returned {Count} results (after server-side filtering)", results.Count);

        // Filter-only fallback for enumeration queries.
        // A hybrid (keyword + vector) search only returns documents that *match the query*;
        // the structured filters merely restrict the candidate set. So a conceptual query
        // ("fiscaliteit") whose literal token isn't in the sparse metadata text - and whose
        // vector neighbours are empty when the metadata index has no embeddings - yields 0,
        // even though dozens of documents satisfy the year/ministry/type filter. In that case
        // re-run as a pure filter enumeration (search="*", no vector) so "which evaluations
        // match <filters>" stays complete instead of collapsing onto the year-unfiltered
        // content search. Once metadata embeddings are populated the hybrid search returns
        // ranked matches and this fallback no longer fires.
        if (results.Count == 0 && !string.IsNullOrEmpty(searchOptions.Filter) && searchText != "*")
        {
            _logger.LogInformation(
                "Metadata search returned 0 with filters present - falling back to filter-only enumeration");

            var fallbackOptions = new SearchOptions
            {
                Size = 1000,
                IncludeTotalCount = false,
                Filter = searchOptions.Filter
            };
            foreach (var field in fieldsToSelect)
            {
                fallbackOptions.Select.Add(field);
            }

            var fallbackResponse = await _searchClient.SearchAsync<AzureMetadataDocument>(
                "*",
                fallbackOptions,
                cancellationToken);

            await foreach (var result in fallbackResponse.Value.GetResultsAsync())
            {
                results.Add(MapToEvaluatieMetadata(result.Document));
            }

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
        // with the server-side search.ismatch filter and tolerates short/multi-chapter values.
        if (ministry.HasValue)
        {
            var ministryName = ministry.Value.GetChapterMatchTerm();
            filtered = filtered.Where(r =>
                r.Chapter != null &&
                r.Chapter.Contains(ministryName, StringComparison.OrdinalIgnoreCase));
        }

        return filtered.ToList();
    }

    /// <summary>
    /// Search documents index by organizations filter only (no text query).
    /// Returns distinct evaluationIds matching the filter.
    /// </summary>
    private async Task<HashSet<string>> SearchDocumentsByFilterOnlyAsync(
        string[] organizations,
        CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Searching documents index by organizations filter only: {Organizations}", 
                string.Join(", ", organizations));

            var searchOptions = new SearchOptions
            {
                Size = 1000,  // Get all matching documents
                IncludeTotalCount = false
            };

            // Build organizations filter
            var organizationFilters = organizations.Select(org => 
                $"organizations/any(o: o eq '{org.Replace("'", "''")}')" );
            searchOptions.Filter = string.Join(" or ", organizationFilters);
            _logger.LogDebug("Applying filter: {Filter}", searchOptions.Filter);

            // Only select evaluationId - minimize data transfer
            searchOptions.Select.Add("evaluationId");

            // Use wildcard search with filter
            var response = await _documentsSearchClient.SearchAsync<SearchDocument>(
                "*", 
                searchOptions, 
                cancellationToken);

            var evaluationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chunkCount = 0;
            
            await foreach (var result in response.Value.GetResultsAsync())
            {
                chunkCount++;
                if (result.Document.TryGetValue("evaluationId", out var evaluationIdObj))
                {
                    var evaluationId = evaluationIdObj?.ToString();
                    if (!string.IsNullOrEmpty(evaluationId))
                    {
                        evaluationIds.Add(evaluationId);
                    }
                }
            }

            _logger.LogInformation(
                "Filter-only search found {ChunkCount} chunks mapping to {DocumentCount} unique documents",
                chunkCount,
                evaluationIds.Count);

            return evaluationIds;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, 
                "Failed to search documents by filter, returning empty results");
            return new HashSet<string>();
        }
    }

    /// <summary>
    /// Search documents index for evaluationIds matching the query.
    /// Uses hybrid search (semantic + keyword) on content chunks.
    /// Returns distinct evaluationIds only (lightweight).
    /// </summary>
    private async Task<HashSet<string>> SearchDocumentsForEvaluationIdsAsync(
        string query,
        ReadOnlyMemory<float> embedding,
        string[]? organizations,
        CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogDebug("Searching documents index for content matches: {Query}", query);

            var searchOptions = new SearchOptions
            {
                Size = 50,  // Get more chunks to find diverse documents
                IncludeTotalCount = false
            };

            // Add organizations filter if provided
            if (organizations != null && organizations.Length > 0)
            {
                var organizationFilters = organizations.Select(org => 
                    $"organizations/any(o: o eq '{org.Replace("'", "''")}')");
                searchOptions.Filter = string.Join(" or ", organizationFilters);
                _logger.LogDebug("Applying organizations filter: {Filter}", searchOptions.Filter);
            }

            // Add vector search for semantic content matching
            var vectorQuery = new VectorizedQuery(embedding.ToArray())
            {
                KNearestNeighborsCount = 50,
                Fields = { "contentVector" }
            };
            
            searchOptions.VectorSearch = new VectorSearchOptions
            {
                Queries = { vectorQuery }
            };

            // Only select evaluationId - minimize data transfer
            searchOptions.Select.Add("evaluationId");

            var response = await _documentsSearchClient.SearchAsync<SearchDocument>(
                query, 
                searchOptions, 
                cancellationToken);

            var evaluationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var chunkCount = 0;
            
            await foreach (var result in response.Value.GetResultsAsync())
            {
                chunkCount++;
                if (result.Document.TryGetValue("evaluationId", out var evaluationIdObj))
                {
                    var evaluationId = evaluationIdObj?.ToString();
                    if (!string.IsNullOrEmpty(evaluationId))
                    {
                        evaluationIds.Add(evaluationId);
                    }
                }
            }

            _logger.LogInformation(
                "Found {ChunkCount} content chunks mapping to {DocumentCount} unique documents",
                chunkCount,
                evaluationIds.Count);

            return evaluationIds;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, 
                "Failed to search documents index for content matches, continuing with metadata-only results");
            return new HashSet<string>();
        }
    }

    /// <summary>
    /// Fetch full metadata from evaluaties index for specific evaluationIds.
    /// Used to get metadata for documents that only matched via content.
    /// </summary>
    private async Task<List<EvaluatieMetadata>> FetchMetadataByIdsAsync(
        IEnumerable<string> evaluationIds,
        CancellationToken cancellationToken)
    {
        var ids = evaluationIds.ToList();
        if (ids.Count == 0)
        {
            return new List<EvaluatieMetadata>();
        }

        try
        {
            _logger.LogDebug("Fetching metadata for {Count} documents from evaluaties index", ids.Count);

            var searchOptions = new SearchOptions
            {
                Size = ids.Count,
                IncludeTotalCount = false
            };

            // Build filter for specific IDs using search.in()
            var escapedIds = ids.Select(id => id.Replace("'", "''"));
            var idList = string.Join("|", escapedIds);
            searchOptions.Filter = $"search.in(id, '{idList}', '|')";

            // Select metadata fields
            var fieldsToSelect = new[]
            {
                "id", "title", "researchType", "status", "completionYear", 
                "departments", "chapter", "sourceUrl", "additionalInfo", 
                "artifacts", "parsedDocumentUrls", "language", "indexedAt"
            };
            foreach (var field in fieldsToSelect)
            {
                searchOptions.Select.Add(field);
            }

            var response = await _searchClient.SearchAsync<AzureMetadataDocument>(
                "*",  // Wildcard search with filter
                searchOptions, 
                cancellationToken);

            var results = new List<EvaluatieMetadata>();
            await foreach (var result in response.Value.GetResultsAsync())
            {
                results.Add(MapToEvaluatieMetadata(result.Document));
            }

            _logger.LogDebug("Fetched metadata for {Count} documents", results.Count);
            return results;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch metadata for content-matched documents");
            return new List<EvaluatieMetadata>();
        }
    }

    private EvaluatieMetadata MapToEvaluatieMetadata(AzureMetadataDocument doc)
    {
        return new EvaluatieMetadata
        {
            Id = doc.Id,
            Title = doc.Title,
            Status = doc.Status,
            ResearchType = doc.ResearchType,
            CompletionYear = doc.CompletionYear,
            Departments = doc.Departments,
            Chapter = doc.Chapter,
            SourceUrl = doc.SourceUrl,
            AdditionalInfo = doc.AdditionalInfo,
            Artifacts = doc.Artifacts ?? new List<string>(),
            ParsedDocumentUrls = doc.ParsedDocumentUrls ?? new List<string>(),
            Language = doc.Language,
            CrawledAt = doc.CrawledAt,
            ParsedAt = doc.ParsedAt
        };
    }

    // Internal Azure Search document model - field names match Azure Search index schema (lowercase)
    private class AzureMetadataDocument
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;
        
        [System.Text.Json.Serialization.JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;
        
        [System.Text.Json.Serialization.JsonPropertyName("status")]
        public string? Status { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("researchType")]
        public string? ResearchType { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("completionYear")]
        public int? CompletionYear { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("departments")]
        public string? Departments { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("chapter")]
        public string? Chapter { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("sourceUrl")]
        public string SourceUrl { get; set; } = string.Empty;
        
        [System.Text.Json.Serialization.JsonPropertyName("additionalInfo")]
        public string? AdditionalInfo { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("artifacts")]
        public List<string>? Artifacts { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("parsedDocumentUrls")]
        public List<string>? ParsedDocumentUrls { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("language")]
        public string Language { get; set; } = "nl";
        
        [System.Text.Json.Serialization.JsonPropertyName("crawledAt")]
        public DateTime CrawledAt { get; set; }
        
        [System.Text.Json.Serialization.JsonPropertyName("parsedAt")]
        public DateTime ParsedAt { get; set; }
    }
}