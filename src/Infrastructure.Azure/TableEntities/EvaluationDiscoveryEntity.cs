using Azure;
using Azure.Data.Tables;
using System.Text.Json;

namespace EvaluatiesConnector.Infrastructure.Azure.TableEntities;

/// <summary>
/// Table entity for evaluation discovery metadata (versioned).
/// PartitionKey: evaluationId
/// RowKey: "discovery-{timestamp}" (e.g., "discovery-20251220143000")
/// This allows tracking changes to evaluation metadata over time.
/// </summary>
public class EvaluationDiscoveryEntity : ITableEntity
{
    // ITableEntity required properties
    public string PartitionKey { get; set; } = string.Empty;  // evaluationId
    public string RowKey { get; set; } = string.Empty;         // "discovery-{timestamp}"
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    // Core identifiers
    public string EvaluationId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? AdditionalInfo { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;

    // Searchable/filterable metadata
    public string? Status { get; set; }
    public string? ResearchType { get; set; }
    public int? CompletionYear { get; set; }
    public string? Departments { get; set; }
    public string? Chapter { get; set; }
    public string Language { get; set; } = "nl";

    // Timestamps
    public DateTime CrawledAt { get; set; }
    public DateTime ParsedAt { get; set; }

    // Artifacts array (serialized as JSON)
    public string ArtifactsJson { get; set; } = "[]";

    // Helper to generate versioned RowKey
    public static string GenerateRowKey(DateTime timestamp) =>
        $"discovery-{timestamp:yyyyMMddHHmmss}";

    // Helper to parse timestamp from RowKey
    public static DateTime? ParseTimestampFromRowKey(string rowKey)
    {
        if (!rowKey.StartsWith("discovery-") || rowKey.Length != 23)
            return null;

        var timestampStr = rowKey.Substring(10); // "20251220143000"
        if (DateTime.TryParseExact(timestampStr, "yyyyMMddHHmmss", 
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var timestamp))
        {
            return timestamp;
        }

        return null;
    }

    // Artifact helper class for JSON serialization
    public class ArtifactData
    {
        public string Name { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string? ContentType { get; set; }
    }

    // Helper methods for artifacts
    public List<ArtifactData> GetArtifacts() =>
        JsonSerializer.Deserialize<List<ArtifactData>>(ArtifactsJson) ?? new();
    
    public void SetArtifacts(IEnumerable<ArtifactData> artifacts) =>
        ArtifactsJson = JsonSerializer.Serialize(artifacts);
}
