using System.Text;
using System.Text.RegularExpressions;

namespace EvaluatiesConnector.Application.Ingestion.src.Utilities;

/// <summary>
///     Generates deterministic artifact IDs from evaluation names and artifact names.
///     IDs are used for tracking in state.json, but NOT for folder paths.
/// </summary>
public static class ArtifactIdGenerator
{
    /// <summary>
    ///     Generates a unique artifact ID from evaluation and artifact names.
    ///     Example: ("IBO Klimaat", "Hoofdrapport.pdf") -> "ibo-klimaat-hoofdrapport"
    ///     NOTE: This ID is for tracking only. Use GetFolderName() for storage paths.
    /// </summary>
    /// <param name="evaluationName">The name of the evaluation/policy</param>
    /// <param name="artifactName">The name of the artifact (e.g., PDF filename)</param>
    /// <returns>Unique artifact ID combining evaluation and artifact names</returns>
    public static string Generate(string evaluationName, string artifactName)
    {
        if (string.IsNullOrWhiteSpace(evaluationName))
            throw new ArgumentException("Evaluation name cannot be null or empty", nameof(evaluationName));
        
        if (string.IsNullOrWhiteSpace(artifactName))
            throw new ArgumentException("Artifact name cannot be null or empty", nameof(artifactName));

        // Remove file extension from artifact name
        var artifactNameWithoutExtension = Path.GetFileNameWithoutExtension(artifactName);

        // Combine the names for unique ID
        var combined = $"{evaluationName}-{artifactNameWithoutExtension}";

        // Sanitize: lowercase, remove special characters, replace spaces with hyphens
        var sanitized = Sanitize(combined);

        return sanitized;
    }

    /// <summary>
    ///     Gets the folder name to use in storage paths (artifact name only).
    ///     Example: "Hoofdrapport.pdf" -> "hoofdrapport"
    /// </summary>
    public static string GetFolderName(string artifactName)
    {
        if (string.IsNullOrWhiteSpace(artifactName))
            throw new ArgumentException("Artifact name cannot be null or empty", nameof(artifactName));

        var artifactNameWithoutExtension = Path.GetFileNameWithoutExtension(artifactName);
        return Sanitize(artifactNameWithoutExtension);
    }

    /// <summary>
    ///     Sanitizes a string to be safe for use as a folder/file name.
    ///     Converts to lowercase, replaces spaces with hyphens, removes special characters.
    /// </summary>
    private static string Sanitize(string input)
    {
        // Convert to lowercase
        var result = input.ToLowerInvariant();

        // Replace spaces, underscores, and multiple hyphens with a single hyphen
        result = Regex.Replace(result, @"[\s_]+", "-");

        // Remove any character that is not alphanumeric or hyphen
        result = Regex.Replace(result, @"[^a-z0-9-]", "");

        // Remove multiple consecutive hyphens
        result = Regex.Replace(result, @"-+", "-");

        // Trim hyphens from start and end
        result = result.Trim('-');

        return result;
    }
}
