namespace EvaluatiesConnector.Application.Query.SearchDocuments;

using EvaluatiesConnector.Domain.Domain;

/// <summary>
///     Options for controlling search behavior, including entity filtering.
/// </summary>
public class SearchDocumentsOptions
{
    /// <summary>
    ///     Organization names to filter by. Examples: ["PVV", "VVD", "CPB", "Accenture"]
    /// </summary>
    public string[]? Organizations { get; set; }

    /// <summary>
    ///     Evaluation IDs to filter by (e.g., "ibo-klimaat", "ibo-doelmatig-hoger-onderwijs")
    /// </summary>
    public string? EvaluationFilter { get; set; }

    /// <summary>
    ///     Evaluation types to filter by
    /// </summary>
    public DocumentType[]? Types { get; set; }

    /// <summary>
    ///     Year filter. Formats: 
    ///     - '2020' (exact match)
    ///     - '2018-2022' (range, inclusive)
    ///     - '2019,2020,2023' (list of specific years)
    ///     - '>2030', '>=2031', '<2020', '<=2019' (comparison operators)
    /// </summary>
    public string? Years { get; set; }

    /// <summary>
    ///     Ministry/department to filter by
    /// </summary>
    public Ministry? Ministry { get; set; }
}
