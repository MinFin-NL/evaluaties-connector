using EvaluatiesConnector.Domain.Domain;

namespace EvaluatiesConnector.Application.Query.DiscoverEvaluaties;

/// <summary>
///     Options for discovering policy evaluations. Protocol-agnostic.
/// </summary>
public class DiscoverEvaluatiesOptions
{
    public string? Query { get; set; }
    public DocumentType[]? Types { get; set; }
    public DocumentStatus[]? Statuses { get; set; }
    public string? Years { get; set; }
    public Ministry? Ministry { get; set; }
    public string[]? Organizations { get; set; }
}

/// <summary>
///     Result from discovering evaluations
/// </summary>
public class DiscoverEvaluatiesResult
{
    public List<EvaluatieMetadata> Evaluaties { get; set; } = new();
    public int TotalCount { get; set; }
    public string? ErrorMessage { get; set; }
    public bool IsSuccess => ErrorMessage == null;
}