namespace EvaluatiesConnector.Domain;

/// <summary>
///     Type of year filter operation
/// </summary>
public enum YearFilterType
{
    /// <summary>Single year exact match (e.g., "2020")</summary>
    Exact,
    
    /// <summary>Multiple specific years (e.g., "2020,2023,2025")</summary>
    List,
    
    /// <summary>Year range inclusive (e.g., "2020-2023")</summary>
    Range,
    
    /// <summary>Comparison operator (e.g., ">2030", ">=2031", "<2020", "<=2019")</summary>
    Comparison
}

/// <summary>
///     Structured representation of a year filter, preserving semantic intent.
///     Used to generate appropriate OData filters and client-side comparisons.
/// </summary>
public class YearFilter
{
    /// <summary>Type of filter operation</summary>
    public YearFilterType Type { get; init; }
    
    /// <summary>For Exact type: the single year value</summary>
    public int? SingleYear { get; init; }
    
    /// <summary>For List type: the list of specific years</summary>
    public List<int> Years { get; init; } = new();
    
    /// <summary>For Range type: the start year (inclusive)</summary>
    public int? RangeStart { get; init; }
    
    /// <summary>For Range type: the end year (inclusive)</summary>
    public int? RangeEnd { get; init; }
    
    /// <summary>For Comparison type: the operator (>, >=, <, <=)</summary>
    public string? Operator { get; init; }
    
    /// <summary>For Comparison type: the comparison value</summary>
    public int? ComparisonValue { get; init; }
    
    /// <summary>
    ///     Gets all individual years represented by this filter (for client-side filtering).
    ///     Only applicable for Exact, List, and Range types. Returns empty for Comparison.
    /// </summary>
    public IEnumerable<int> GetIndividualYears()
    {
        return Type switch
        {
            YearFilterType.Exact => SingleYear.HasValue ? new[] { SingleYear.Value } : Array.Empty<int>(),
            YearFilterType.List => Years,
            YearFilterType.Range when RangeStart.HasValue && RangeEnd.HasValue => 
                Enumerable.Range(RangeStart.Value, RangeEnd.Value - RangeStart.Value + 1),
            _ => Array.Empty<int>()
        };
    }
    
    /// <summary>
    ///     Checks if a year matches this filter (for client-side filtering).
    /// </summary>
    public bool Matches(int year)
    {
        return Type switch
        {
            YearFilterType.Exact => year == SingleYear,
            YearFilterType.List => Years.Contains(year),
            YearFilterType.Range => year >= RangeStart && year <= RangeEnd,
            YearFilterType.Comparison => Operator switch
            {
                ">" => year > ComparisonValue,
                ">=" => year >= ComparisonValue,
                "<" => year < ComparisonValue,
                "<=" => year <= ComparisonValue,
                _ => false
            },
            _ => false
        };
    }
}
