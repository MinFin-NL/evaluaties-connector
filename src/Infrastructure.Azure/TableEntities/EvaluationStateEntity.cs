using Azure;
using Azure.Data.Tables;
using System.Text.Json;

namespace EvaluatiesConnector.Infrastructure.Azure.TableEntities;

/// <summary>
/// Table entity for evaluation pipeline state.
/// PartitionKey: evaluationId
/// RowKey: "state" (constant)
/// </summary>
public class EvaluationStateEntity : ITableEntity
{
    // ITableEntity required properties
    public string PartitionKey { get; set; } = string.Empty;  // evaluationId
    public string RowKey { get; set; } = "state";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    // Domain properties
    public string EvaluationId { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    
    // Discovery metadata (previously in separate discovery table)
    public string Title { get; set; } = string.Empty;
    public string? AdditionalInfo { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    public string? ResearchType { get; set; }
    public int? CompletionYear { get; set; }
    public string? Departments { get; set; }
    public string? Chapter { get; set; }
    public string Language { get; set; } = "nl";
    public DateTime? CrawledAt { get; set; }
    public DateTime? ParsedAt { get; set; }
    
    // Arrays serialized as JSON
    public string ArtifactUrlsJson { get; set; } = "[]";
    public string ArtifactIdsJson { get; set; } = "[]";
    public string ArtifactNamesJson { get; set; } = "[]";
    
    public string? Status { get; set; }
    
    // Pipeline stage timestamps
    public DateTime? IngestedAt { get; set; }
    public DateTime? ExtractedAt { get; set; }
    public DateTime? GeneratedAt { get; set; }
    public DateTime? IndexedAt { get; set; }
    
    public DateTime? DeletedAt { get; set; }

    // Helper methods for array serialization
    public List<string> GetArtifactUrls() => 
        JsonSerializer.Deserialize<List<string>>(ArtifactUrlsJson) ?? new();
    
    public void SetArtifactUrls(List<string> urls) =>
        ArtifactUrlsJson = JsonSerializer.Serialize(urls);

    public List<string> GetArtifactIds() =>
        JsonSerializer.Deserialize<List<string>>(ArtifactIdsJson) ?? new();
    
    public void SetArtifactIds(List<string> ids) =>
        ArtifactIdsJson = JsonSerializer.Serialize(ids);

    public List<string> GetArtifactNames() =>
        JsonSerializer.Deserialize<List<string>>(ArtifactNamesJson) ?? new();
    
    public void SetArtifactNames(List<string> names) =>
        ArtifactNamesJson = JsonSerializer.Serialize(names);
}
