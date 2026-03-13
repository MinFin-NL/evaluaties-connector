using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;

public class ChunkingService
{
    private const int MaxChunkSize = 2000; // characters - optimal for policy documents
    private const int MinChunkSize = 800; // minimum size to avoid tiny fragments
    private const int MaxPageGap = 3; // allow gaps for blank pages (Azure DI skips empty pages)
    private readonly ILogger<ChunkingService> _logger;

    public ChunkingService(ILogger<ChunkingService> logger)
    {
        _logger = logger;
    }

    // Combine semantic chunks into larger chunks suitable for RAG
    public List<TextChunk> CreateRagChunks(
        List<SemanticChunk> semanticChunks,
        string evaluationId,
        string artifactName)
    {
        var ragChunks = new List<TextChunk>();
        var currentChunk = new List<SemanticChunk>();
        var currentSize = 0;
        var chunkIndex = 0;
        string? currentHeading = null;
        string? currentSection = null; // Track current section from Azure DI

        // IMPORTANT: Sort by page number first to ensure reading order
        var sortedChunks = semanticChunks.OrderBy(c => c.PageNumber).ToList();

        for (var i = 0; i < sortedChunks.Count; i++)
        {
            var semanticChunk = sortedChunks[i];
            var isLastChunk = i == sortedChunks.Count - 1;

            // Update section context using Azure Document Intelligence exact role names
            if ("title".Equals(semanticChunk.Role, StringComparison.OrdinalIgnoreCase) ||
                "sectionHeading".Equals(semanticChunk.Role, StringComparison.OrdinalIgnoreCase))
                currentSection = semanticChunk.Content.Trim();

            // Check for page gaps FIRST - don't combine non-consecutive pages
            if (currentChunk.Any())
            {
                var lastPage = currentChunk.Last().PageNumber;
                var currentPage = semanticChunk.PageNumber;
                var pageGap = Math.Abs(currentPage - lastPage);

                // If there's a gap of more than MaxPageGap pages, save current chunk and start new one
                if (pageGap > MaxPageGap && currentChunk.Any())
                {
                    // Save current chunk regardless of size (page continuity is more important)
                    ragChunks.Add(CreateTextChunk(currentChunk, evaluationId, artifactName, chunkIndex, currentHeading,
                        currentSection));
                    currentChunk.Clear();
                    currentSize = 0;
                    chunkIndex++;
                    currentHeading = null; // Reset heading for new section
                }
            }

            // Track headings for context using Azure Document Intelligence semantic roles
            var isHeading = semanticChunk.Role?.Contains("title", StringComparison.OrdinalIgnoreCase) == true ||
                            semanticChunk.Role?.Contains("sectionHeading", StringComparison.OrdinalIgnoreCase) == true;

            if (isHeading && semanticChunk.Content.Length < 100)
            {
                // Store subsection headings (not major section titles) for better context
                if (!"title".Equals(semanticChunk.Role, StringComparison.OrdinalIgnoreCase) &&
                    !"sectionHeading".Equals(semanticChunk.Role, StringComparison.OrdinalIgnoreCase))
                    currentHeading = semanticChunk.Content.Trim();

                // Add heading to current chunk instead of creating standalone chunk
                if (currentChunk.Any())
                {
                    currentChunk.Add(semanticChunk);
                    currentSize += semanticChunk.Content.Length;
                }
                else
                {
                    // Start new chunk with heading, will combine with next content
                    currentChunk.Add(semanticChunk);
                    currentSize += semanticChunk.Content.Length;
                }

                continue;
            }

            // Check if adding this chunk would exceed max size
            if (currentSize + semanticChunk.Content.Length > MaxChunkSize && currentChunk.Any())
                // Only save if we've reached minimum size, unless it's the last chunk
                if (currentSize >= MinChunkSize || isLastChunk)
                {
                    ragChunks.Add(CreateTextChunk(currentChunk, evaluationId, artifactName, chunkIndex, currentHeading,
                        currentSection));

                    // Start new chunk
                    currentChunk.Clear();
                    currentSize = 0;
                    chunkIndex++;
                    currentHeading = null;
                }

            currentChunk.Add(semanticChunk);
            currentSize += semanticChunk.Content.Length;

            // For very small chunks (like footnotes), keep accumulating unless we're at the end
            if (currentSize < MinChunkSize && !isLastChunk) continue;

            // If we've reached a good size and hit a section boundary, save the chunk
            var isHeadingElement = semanticChunk.Role?.Contains("title", StringComparison.OrdinalIgnoreCase) == true ||
                                   semanticChunk.Role?.Contains("sectionHeading", StringComparison.OrdinalIgnoreCase) ==
                                   true;

            if (currentSize >= MinChunkSize && isHeadingElement && i < sortedChunks.Count - 1)
            {
                ragChunks.Add(CreateTextChunk(currentChunk, evaluationId, artifactName, chunkIndex, currentHeading,
                    currentSection));
                currentChunk.Clear();
                currentSize = 0;
                chunkIndex++;
                currentHeading = null;
            }
        }

        // Add final chunk if it has content
        if (currentChunk.Any())
            ragChunks.Add(CreateTextChunk(currentChunk, evaluationId, artifactName, chunkIndex, currentHeading,
                currentSection));

        _logger.LogInformation(
            "Created {RagChunkCount} RAG chunks from {SemanticChunkCount} semantic chunks for artifact {ArtifactName}",
            ragChunks.Count, semanticChunks.Count, artifactName);
        return ragChunks;
    }

    private TextChunk CreateTextChunk(
        List<SemanticChunk> semanticChunks,
        string evaluationId,
        string artifactName,
        int chunkIndex,
        string? heading,
        string? currentSection)
    {
        var content = string.Join("\n\n", semanticChunks.Select(c => c.Content));
        var pageNumbers = semanticChunks.Select(c => c.PageNumber).Distinct().OrderBy(p => p).ToArray();
        var chunkId = $"{evaluationId}-{SanitizeForId(artifactName)}-chunk-{chunkIndex}";

        // Determine primary semantic role from Azure Document Intelligence
        var primaryRole = semanticChunks
            .Where(c => !string.IsNullOrEmpty(c.Role))
            .GroupBy(c => c.Role)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault()?.Key ?? "content";

        // Extract section and heading using Azure DI semantic understanding
        var (section, specificHeading) =
            ExtractSectionAndHeadingFromAzureDI(semanticChunks.ToArray(), currentSection ?? string.Empty, heading ?? string.Empty);

        // Simple title for citations
        var title = !string.IsNullOrWhiteSpace(specificHeading)
            ? $"{specificHeading} - {artifactName}"
            : artifactName;

        // Create compact semantic elements with essential context
        var compactElements = semanticChunks.Select(chunk => new CompactSemanticElement
        {
            Role = chunk.Role,
            ContentType = chunk.ContentType,
            PageNumber = chunk.PageNumber,
            Content = chunk.Content.Length > 100 ? chunk.Content.Substring(0, 97) + "..." : chunk.Content
        }).ToList();

        return new TextChunk
        {
            Id = chunkId,
            ContentChunk = content,
            PageNumbers = pageNumbers,
            Section = section,
            SemanticRole = primaryRole,
            EvaluationId = evaluationId,
            ArtifactName = artifactName,
            EvaluationTitle = title,
            ChunkIndex = chunkIndex,
            Heading = specificHeading,
            CompactElements = compactElements,
            ChunkId = chunkId
        };
    }

    /// <summary>
    ///     Extract section and heading information from Azure Document Intelligence semantic chunks
    /// </summary>
    private static (string section, string specificHeading) ExtractSectionAndHeadingFromAzureDI(
        SemanticChunk[] semanticChunks,
        string currentSection,
        string fallbackHeading)
    {
        var section = currentSection ?? "General";
        var specificHeading = fallbackHeading ?? string.Empty;

        // Look for title and sectionHeading elements in the semantic chunks
        foreach (var chunk in semanticChunks)
        {
            // Use title role as section if available
            if (chunk.Role?.Equals("title", StringComparison.OrdinalIgnoreCase) == true)
                section = chunk.Content?.Trim() ?? section;

            // Use section heading role as specific heading if available
            if (chunk.Role?.Equals("sectionHeading", StringComparison.OrdinalIgnoreCase) == true)
                specificHeading = chunk.Content?.Trim() ?? specificHeading;
        }

        return (section, specificHeading);
    }

    private static string CleanSectionTitle(string rawTitle)
    {
        // Clean up section titles from Document Intelligence
        return rawTitle.Trim();
    }

    private static string SanitizeForId(string input)
    {
        // URL decode first to handle %XX encoded characters
        var decoded = Uri.UnescapeDataString(input);
        
        // Replace or remove all characters that aren't alphanumeric, dash, or underscore
        return System.Text.RegularExpressions.Regex.Replace(
            decoded.ToLowerInvariant()
                .Replace(" ", "-")
                .Replace("/", "-")
                .Replace("\\", "-")
                .Replace(".", "-")
                .Replace("(", "")
                .Replace(")", "")
                .Replace("[", "")
                .Replace("]", "")
                .Replace("{", "")
                .Replace("}", "")
                .Replace("&", "and")
                .Replace("+", "plus"),
            "[^a-z0-9-_]",  // Keep only alphanumeric, dash, underscore
            ""              // Remove everything else
        ).Replace("--", "-");  // Clean up double dashes
    }
}