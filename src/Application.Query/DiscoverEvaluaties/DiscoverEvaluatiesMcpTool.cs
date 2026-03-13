using System.ComponentModel;
using System.Text.Json;
using EvaluatiesConnector.Domain.Domain;
using ModelContextProtocol.Server;

namespace EvaluatiesConnector.Application.Query.DiscoverEvaluaties;

/// <summary>
///     MCP tool adapter for discovering policy evaluations.
///     Thin wrapper around DiscoverEvaluatiesExecutor - only handles MCP protocol concerns.
/// </summary>
[McpServerToolType]
public class DiscoverEvaluatiesMcpTool
{
    private readonly DiscoverEvaluatiesExecutor _executor;

    public DiscoverEvaluatiesMcpTool(DiscoverEvaluatiesExecutor executor)
    {
        _executor = executor;
    }

    [McpServerTool(Name = "discover")]
    [Description("Find evaluations by metadata. Returns evaluationId for each result.")]
    public async Task<string> DiscoverEvaluaties(
        [Description("Search terms for titles/metadata")]
        string? query = null,
        [Description("Filter by evaluation type(s)")]
        DocumentType[]? types = null,
        [Description("Filter by evaluation status(es)")]
        DocumentStatus[]? statuses = null,
        [Description("Year filter: '2020' (exact), '2018-2022' (range), '2019,2020,2023' (list), '>2030' '>=2031' '<2020' '<=2019' (comparison)")] 
        string? years = null,
        [Description("Ministry/department to filter by")]
        Ministry? ministry = null,
        [Description("Filter by organizations mentioned in documents")]
        string[]? organizations = null,
        CancellationToken cancellationToken = default)
    {
        // Simple connectivity test
        if (!string.IsNullOrWhiteSpace(query) && query.Equals("TEST", StringComparison.OrdinalIgnoreCase))
            return "✅ MCP Tool is working correctly! Connection established.";

        // Call the protocol-agnostic executor
        var options = new DiscoverEvaluatiesOptions
        {
            Query = query,
            Types = types,
            Statuses = statuses,
            Years = years,
            Ministry = ministry,
            Organizations = organizations
        };

        var result = await _executor.DiscoverAsync(options, cancellationToken);

        // Handle errors from executor
        if (!result.IsSuccess) return $"FOUT: {result.ErrorMessage}";

        // Handle no results
        if (result.TotalCount == 0) return BuildNoResultsMessage(query, types, statuses, years, ministry, options.Organizations);

        // Build MCP-formatted response
        return BuildSuccessResponse(result, query, types, statuses, years, ministry, options.Organizations);
    }

    private string BuildNoResultsMessage(string? query, DocumentType[]? types, DocumentStatus[]? statuses,
        string? years, Ministry? ministry, string[]? organizations)
    {
        var resultData = new
        {
            totalCount = 0,
            message = "Geen beleidsevaluaties gevonden met deze criteria.",
            searchCriteria = new
            {
                query = query ?? "",
                types = types?.Select(t => t.GetDisplayName()).ToArray() ?? Array.Empty<string>(),
                statuses = statuses?.Select(s => s.GetDisplayName()).ToArray() ?? Array.Empty<string>(),
                years = years ?? "",
                ministry = ministry?.GetDisplayName() ?? "",
                organizations = organizations ?? Array.Empty<string>()
            }
        };

        return JsonSerializer.Serialize(resultData, new JsonSerializerOptions { WriteIndented = true });
    }

    private string BuildSuccessResponse(DiscoverEvaluatiesResult result, string? query, DocumentType[]? types,
        DocumentStatus[]? statuses, string? years, Ministry? ministry, string[]? organizations)
    {
        var evaluaties = result.Evaluaties.Select(e =>
        {
            return new
            {
                evaluationId = e.Id,
                title = e.Title,
                type = e.ResearchType ?? "",
                status = e.Status ?? "",
                year = e.CompletionYear,
                chapter = e.Chapter ?? "",
                departments = e.Departments ?? "",
                url = e.SourceUrl,
                additionalInfo = e.AdditionalInfo ?? "",
                availableDocuments = e.Artifacts.Count > 0 ? e.Artifacts.ToArray() : Array.Empty<string>()
            };
        }).ToList();

        var resultData = new
        {
            totalCount = result.TotalCount,
            evaluaties
        };

        return JsonSerializer.Serialize(resultData, new JsonSerializerOptions { WriteIndented = true });
    }
}
