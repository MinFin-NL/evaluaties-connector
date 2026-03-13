using System.CommandLine;

namespace EvaluatiesConnector.Interface.CLI.Commands.Pipeline;

/// <summary>
/// Reusable command-line options for pipeline commands.
/// </summary>
public static class PipelineOptions
{
    /// <summary>
    /// Creates --parallelism option with configurable default and description.
    /// </summary>
    public static Option<int> CreateParallelismOption(
        int defaultValue = 3,
        string? customDescription = null)
    {
        var description = customDescription ??
                         $"Number of concurrent operations (1 = sequential, 3-5 = parallel for Azure Standard tier, default: {defaultValue})";

        return new Option<int>(
            "--parallelism",
            description: description,
            getDefaultValue: () => defaultValue);
    }

    /// <summary>
    /// Creates --force option for reprocessing already-processed items (defaults to false).
    /// </summary>
    public static Option<bool> CreateForceOption()
    {
        return new Option<bool>(
            "--force",
            description: "Force reprocessing of items even if already processed (default: false - skip completed items)",
            getDefaultValue: () => false);
    }

    /// <summary>
    /// Creates --pdf-batch-size option (defaults to 5).
    /// </summary>
    public static Option<int> CreatePdfBatchSizeOption(int defaultValue = 5)
    {
        return new Option<int>(
            "--pdf-batch-size",
            description: $"Number of PDFs to process in parallel within each policy folder (default: {defaultValue})",
            getDefaultValue: () => defaultValue);
    }

    /// <summary>
    /// Validates and constrains parallelism value to acceptable range.
    /// </summary>
    public static int ValidateParallelism(int parallelism, int min = 1, int max = 5, int defaultValue = 3)
    {
        if (parallelism < min || parallelism > max)
            return defaultValue;
        
        return parallelism;
    }
}
