using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure;

/// <summary>
/// Represents the result of a configuration validation.
/// </summary>
public class ValidationResult
{
    public bool IsValid { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;

    private ValidationResult() { }

    public static ValidationResult Success() => new() { IsValid = true };
    
    public static ValidationResult Failure(string errorMessage) => new() 
    { 
        IsValid = false, 
        ErrorMessage = errorMessage 
    };
}

/// <summary>
/// Provides validation utilities for configuration results.
/// </summary>
public static class ValidationHelper
{
    /// <summary>
    /// Validates multiple configuration results and logs errors if any fail.
    /// Returns true if all validations pass, false otherwise.
    /// </summary>
    public static bool ValidateAndLog(ILogger logger, params ValidationResult[] results)
    {
        var failures = results.Where(r => !r.IsValid).ToArray();
        
        if (failures.Length == 0)
            return true;

        foreach (var failure in failures)
        {
            logger.LogError(failure.ErrorMessage);
        }

        return false;
    }

    /// <summary>
    /// Validates multiple configuration results and exits the application if any fail.
    /// </summary>
    public static void ValidateOrExit(ILogger logger, params ValidationResult[] results)
    {
        if (!ValidateAndLog(logger, results))
        {
            Environment.Exit(1);
        }
    }
}
