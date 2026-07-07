using EvaluatiesConnector.Domain;

namespace EvaluatiesConnector.Infrastructure.Postgres;

/// <summary>
///     Shared SQL fragment builders for the search stores.
/// </summary>
internal static class PostgresFilterSql
{
    /// <summary>
    ///     Builds a SQL predicate for a structured year filter. Values are ints,
    ///     so inlining them is injection-safe.
    /// </summary>
    public static string? YearClause(YearFilter filter, string column)
    {
        return filter.Type switch
        {
            YearFilterType.Exact when filter.SingleYear.HasValue =>
                $"{column} = {filter.SingleYear.Value}",
            YearFilterType.List when filter.Years.Count > 0 =>
                $"{column} IN ({string.Join(", ", filter.Years)})",
            YearFilterType.Range when filter.RangeStart.HasValue && filter.RangeEnd.HasValue =>
                $"{column} BETWEEN {filter.RangeStart.Value} AND {filter.RangeEnd.Value}",
            YearFilterType.Comparison when filter.ComparisonValue.HasValue => filter.Operator switch
            {
                ">" => $"{column} > {filter.ComparisonValue.Value}",
                ">=" => $"{column} >= {filter.ComparisonValue.Value}",
                "<" => $"{column} < {filter.ComparisonValue.Value}",
                "<=" => $"{column} <= {filter.ComparisonValue.Value}",
                _ => null
            },
            _ => null
        };
    }
}
