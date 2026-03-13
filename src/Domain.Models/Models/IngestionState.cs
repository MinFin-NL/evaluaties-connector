using System.Text.Json.Serialization;

namespace EvaluatiesConnector.Domain.Models;

/// <summary>
///     Tracks the ingestion state of a policy evaluation for incremental processing.
///     Stored as {evaluationId}/state.json alongside discovery metadata.
/// </summary>
public class IngestionState
{
    /// <summary>
    ///     Unique identifier for the policy evaluation (extracted from URL).
    /// </summary>
    [JsonPropertyName("evaluationId")]
    public string EvaluationId { get; set; } = string.Empty;

    /// <summary>
    ///     SHA256 hash of the source HTML page content.
    ///     Used to detect if metadata or artifacts have changed.
    /// </summary>
    [JsonPropertyName("contentHash")]
    public string ContentHash { get; set; } = string.Empty;

    // Discovery metadata fields (previously stored separately in discovery.json)
    /// <summary>
    ///     Title of the policy evaluation.
    /// </summary>
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>
    ///     Additional information about the evaluation.
    /// </summary>
    [JsonPropertyName("additionalInfo")]
    public string? AdditionalInfo { get; set; }

    /// <summary>
    ///     Source URL where the evaluation was discovered.
    /// </summary>
    [JsonPropertyName("sourceUrl")]
    public string SourceUrl { get; set; } = string.Empty;

    /// <summary>
    ///     Research type (soort) of the evaluation.
    /// </summary>
    [JsonPropertyName("researchType")]
    public string? ResearchType { get; set; }

    /// <summary>
    ///     Completion year of the evaluation.
    /// </summary>
    [JsonPropertyName("completionYear")]
    public int? CompletionYear { get; set; }

    /// <summary>
    ///     Departments responsible for the evaluation.
    /// </summary>
    [JsonPropertyName("departments")]
    public string? Departments { get; set; }

    /// <summary>
    ///     Chapter in which the evaluation appears.
    /// </summary>
    [JsonPropertyName("chapter")]
    public string? Chapter { get; set; }

    /// <summary>
    ///     Language of the evaluation (default: nl).
    /// </summary>
    [JsonPropertyName("language")]
    public string Language { get; set; } = "nl";

    /// <summary>
    ///     When the evaluation was crawled from the website.
    /// </summary>
    [JsonPropertyName("crawledAt")]
    public DateTime? CrawledAt { get; set; }

    /// <summary>
    ///     When the evaluation metadata was parsed.
    /// </summary>
    [JsonPropertyName("parsedAt")]
    public DateTime? ParsedAt { get; set; }

    /// <summary>
    ///     List of artifact URLs (PDFs, documents) associated with this evaluatie.
    ///     Used to detect if new artifacts were added.
    /// </summary>
    [JsonPropertyName("artifactUrls")]
    public List<string> ArtifactUrls { get; set; } = new();

    /// <summary>
    ///     List of artifact IDs (evaluationId-artifactName format) for tracking.
    ///     Example: ["ibo-klimaat-hoofdrapport", "ibo-klimaat-bijlage-1"]
    ///     Storage paths use only the artifact name part (e.g., "hoofdrapport/").
    ///     Used for cleanup when evaluation is deleted.
    /// </summary>
    [JsonPropertyName("artifactIds")]
    public List<string> ArtifactIds { get; set; } = new();

    /// <summary>
    ///     List of human-readable artifact names matching ArtifactIds by index.
    ///     Example: ["Hoofdrapport", "Bijlage 1 - Onderzoeksopzet"]
    ///     Used for display in search results and metadata.
    /// </summary>
    [JsonPropertyName("artifactNames")]
    public List<string> ArtifactNames { get; set; } = new();

    /// <summary>
    ///     Current status of the evaluatie (Aangekondigd, Afgerond, etc.).
    ///     Tracked to detect status transitions.
    /// </summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    /// <summary>
    ///     Timestamp when documents were ingested (PDFs downloaded and chunked).
    ///     Null indicates not yet ingested.
    /// </summary>
    [JsonPropertyName("ingestedAt")]
    public DateTime? IngestedAt { get; set; }

    /// <summary>
    ///     Timestamp when entities and keywords were extracted from chunks.
    ///     Null indicates not yet extracted.
    /// </summary>
    [JsonPropertyName("extractedAt")]
    public DateTime? ExtractedAt { get; set; }

    /// <summary>
    ///     Timestamp when embeddings were generated for chunks.
    ///     Null indicates not yet generated.
    /// </summary>
    [JsonPropertyName("generatedAt")]
    public DateTime? GeneratedAt { get; set; }

    /// <summary>
    ///     Timestamp when the evaluatie was last indexed successfully to Azure Search.
    ///     Null indicates not yet indexed. Non-null means both document chunks AND metadata are indexed.
    ///     Used for incremental processing: skip unchanged evaluations that are already indexed.
    /// </summary>
    [JsonPropertyName("indexedAt")]
    public DateTime? IndexedAt { get; set; }

    /// <summary>
    ///     Timestamp when the evaluatie was marked as deleted (removed from source website).
    ///     Null indicates active/available. Non-null starts retention countdown before cleanup.
    ///     Actual deletion from storage and indexes happens after retention period.
    /// </summary>
    [JsonPropertyName("deletedAt")]
    public DateTime? DeletedAt { get; set; }
}
