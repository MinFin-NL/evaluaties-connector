using EvaluatiesConnector.Domain;

namespace EvaluatiesConnector.Application.Query.Common;

/// <summary>
///     Shared utility for parsing year filter strings into structured YearFilter objects.
///     Supports: single years, ranges, lists, and comparison operators.
/// </summary>
public static class YearFilterParser
{
    private const int MinimumYear = 1973;
    
    /// <summary>
    ///     Parses a year filter string into a structured YearFilter.
    ///     Supported formats:
    ///     - Single year: "2020"
    ///     - Range: "2020-2023" (inclusive)
    ///     - List: "2020,2023,2025" (comma-separated)
    ///     - Comparison: ">2030", ">=2031", "<2020", "<=2019"
    /// </summary>
    public static (bool IsSuccess, YearFilter? Filter, string? ErrorMessage) Parse(string? years)
    {
        if (string.IsNullOrWhiteSpace(years))
            return (true, null, null);

        var trimmed = years.Trim();
        
        // Check for comparison operators first
        if (trimmed.StartsWith(">="))
        {
            return ParseComparison(trimmed, ">=", trimmed.Substring(2));
        }
        if (trimmed.StartsWith("<="))
        {
            return ParseComparison(trimmed, "<=", trimmed.Substring(2));
        }
        if (trimmed.StartsWith(">"))
        {
            return ParseComparison(trimmed, ">", trimmed.Substring(1));
        }
        if (trimmed.StartsWith("<"))
        {
            return ParseComparison(trimmed, "<", trimmed.Substring(1));
        }
        
        // Check for range (contains hyphen but not at start)
        if (trimmed.Contains('-'))
        {
            return ParseRange(trimmed);
        }
        
        // Check for list (contains comma)
        if (trimmed.Contains(','))
        {
            return ParseList(trimmed);
        }
        
        // Must be single year
        return ParseSingleYear(trimmed);
    }
    
    private static (bool, YearFilter?, string?) ParseComparison(string original, string op, string valueStr)
    {
        if (!int.TryParse(valueStr.Trim(), out var value))
        {
            return (false, null, 
                $"Invalid comparison '{original}'. Value after '{op}' must be a valid year number.");
        }
        
        if (value < MinimumYear)
        {
            return (false, null, 
                $"Year {value} is out of range. Years must be {MinimumYear} or later.");
        }
        
        return (true, new YearFilter
        {
            Type = YearFilterType.Comparison,
            Operator = op,
            ComparisonValue = value
        }, null);
    }
    
    private static (bool, YearFilter?, string?) ParseRange(string yearStr)
    {
        var parts = yearStr.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        
        if (parts.Length != 2)
        {
            return (false, null, 
                $"Invalid year range format '{yearStr}'. Use format like '2020-2023'.");
        }
        
        if (!int.TryParse(parts[0], out var startYear) || !int.TryParse(parts[1], out var endYear))
        {
            return (false, null, 
                $"Invalid year range format '{yearStr}'. Both parts must be valid year numbers.");
        }
        
        if (startYear < MinimumYear)
        {
            return (false, null, 
                $"Start year {startYear} is out of range. Years must be {MinimumYear} or later.");
        }
        
        if (startYear > endYear)
        {
            return (false, null, 
                $"Invalid year range '{yearStr}'. Start year must be less than or equal to end year.");
        }
        
        return (true, new YearFilter
        {
            Type = YearFilterType.Range,
            RangeStart = startYear,
            RangeEnd = endYear
        }, null);
    }
    
    private static (bool, YearFilter?, string?) ParseList(string yearStr)
    {
        var parts = yearStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var years = new List<int>();
        
        foreach (var part in parts)
        {
            if (!int.TryParse(part, out var year))
            {
                return (false, null, 
                    $"Invalid year '{part}' in list. All values must be valid year numbers.");
            }
            
            if (year < MinimumYear)
            {
                return (false, null, 
                    $"Year {year} is out of range. Years must be {MinimumYear} or later.");
            }
            
            years.Add(year);
        }
        
        if (years.Count == 0)
        {
            return (false, null, "Year list cannot be empty.");
        }
        
        return (true, new YearFilter
        {
            Type = YearFilterType.List,
            Years = years
        }, null);
    }
    
    private static (bool, YearFilter?, string?) ParseSingleYear(string yearStr)
    {
        if (!int.TryParse(yearStr, out var year))
        {
            return (false, null, 
                $"'{yearStr}' is not a valid year.");
        }
        
        if (year < MinimumYear)
        {
            return (false, null, 
                $"Year {year} is out of range. Years must be {MinimumYear} or later.");
        }
        
        return (true, new YearFilter
        {
            Type = YearFilterType.Exact,
            SingleYear = year
        }, null);
    }
}
