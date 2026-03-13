using System.Text.Json.Serialization;

namespace EvaluatiesConnector.Domain.Models;

public class TextChunk
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;

    [JsonPropertyName("content")] public string ContentChunk { get; set; } = string.Empty;

    [JsonPropertyName("pages")] public int[] PageNumbers { get; set; } = Array.Empty<int>();

    [JsonPropertyName("section")] public string? Section { get; set; }

    [JsonPropertyName("type")] public string? SemanticRole { get; set; }

    // Policy metadata
    [JsonPropertyName("evaluationId")] public string EvaluationId { get; set; } = string.Empty;

    [JsonPropertyName("artifact")] public string ArtifactName { get; set; } = string.Empty;

    [JsonPropertyName("title")] public string EvaluationTitle { get; set; } = string.Empty;

    [JsonPropertyName("chunkId")] public string ChunkId { get; set; } = string.Empty;

    // Entity enrichment
    [JsonPropertyName("organizations")] public List<string> Organizations { get; set; } = new();

    [JsonPropertyName("locations")] public List<string> Locations { get; set; } = new();

    // Vector embedding
    [JsonPropertyName("contentVector")] public float[]? ContentVector { get; set; }

    // Utility properties
    [JsonPropertyName("chunkIndex")] public int ChunkIndex { get; set; }

    [JsonPropertyName("sourceUrl")] public string SourceUrl { get; set; } = string.Empty;

    [JsonPropertyName("artifactUrl")] public string ArtifactUrl { get; set; } = string.Empty;

    [JsonPropertyName("parsedDocumentUrl")]
    public string? ParsedDocumentUrl { get; set; }

    [JsonPropertyName("heading")] public string? Heading { get; set; }

    [JsonPropertyName("semanticElements")] public List<CompactSemanticElement> CompactElements { get; set; } = new();

    /// <summary>
    ///     Elements serialized as strings for Azure Search indexing
    ///     Format: "role|type|page|preview"
    /// </summary>
    [JsonIgnore]
    public List<string> ElementsForIndex => CompactElements?.Select(e =>
        $"{e.Role}|{e.ContentType}|{e.PageNumber}|{e.Content}").ToList() ?? new List<string>();

    [JsonPropertyName("status")] public string? Status { get; set; }

    [JsonPropertyName("researchType")] public string? ResearchType { get; set; }

    [JsonPropertyName("completionYear")] public int? CompletionYear { get; set; }

    [JsonPropertyName("departments")] public string? Departments { get; set; }

    [JsonPropertyName("chapter")] public string? Chapter { get; set; }

    [JsonPropertyName("persons")] public List<string> Persons { get; set; } = new();

    [JsonPropertyName("dates")] public List<string> Dates { get; set; } = new();

    [JsonPropertyName("embeddingModel")] public string? EmbeddingModel { get; set; }

    [JsonPropertyName("embeddingDimensions")]
    public int? EmbeddingDimensions { get; set; }

    [JsonPropertyName("enrichedAt")] public DateTimeOffset? EnrichedAt { get; set; }

    [JsonPropertyName("language")] public string Language { get; set; } = "nl";

    [JsonPropertyName("indexedAt")] public DateTimeOffset? IndexedAt { get; set; }
}

/// <summary>
///     Represents a semantic element from Azure Document Intelligence
///     Each element has a specific role (title, sectionHeading, etc.) and content type
/// </summary>
public class SemanticElement
{
    /// <summary>
    ///     Azure Document Intelligence semantic role: title, sectionHeading, footnote, pageHeader, pageFooter, pageNumber
    /// </summary>
    [JsonPropertyName("role")]
    public string Role { get; set; } = "content";

    /// <summary>
    ///     Azure Document Intelligence content type: paragraph, table, figure, formulaBlock
    /// </summary>
    [JsonPropertyName("contentType")]
    public string ContentType { get; set; } = "paragraph";

    /// <summary>
    ///     The actual text content of this semantic element
    /// </summary>
    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;

    /// <summary>
    ///     Page number where this element appears
    /// </summary>
    [JsonPropertyName("pageNumber")]
    public int PageNumber { get; set; }

    /// <summary>
    ///     Confidence score from Azure Document Intelligence (0.0 to 1.0)
    /// </summary>
    [JsonPropertyName("confidence")]
    public float? Confidence { get; set; }

    /// <summary>
    ///     Whether this element is a heading (derived from Role)
    /// </summary>
    [JsonPropertyName("isHeading")]
    public bool IsHeading => Role?.Contains("title", StringComparison.OrdinalIgnoreCase) == true ||
                             Role?.Contains("sectionHeading", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
///     Compact version of semantic element with essential context but reduced verbosity
///     Contains the most important Azure Document Intelligence information without full content
/// </summary>
public class CompactSemanticElement
{
    /// <summary>
    ///     Azure Document Intelligence semantic role
    /// </summary>
    [JsonPropertyName("role")]
    public string Role { get; set; } = "content";

    /// <summary>
    ///     Content type (paragraph, table, figure)
    /// </summary>
    [JsonPropertyName("type")]
    public string ContentType { get; set; } = "paragraph";

    /// <summary>
    ///     Page number where this element appears
    /// </summary>
    [JsonPropertyName("page")]
    public int PageNumber { get; set; }

    /// <summary>
    ///     Truncated content preview (max 100 chars)
    /// </summary>
    [JsonPropertyName("preview")]
    public string Content { get; set; } = string.Empty;
}