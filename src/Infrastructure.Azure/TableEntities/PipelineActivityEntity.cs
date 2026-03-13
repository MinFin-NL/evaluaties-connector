using Azure;
using Azure.Data.Tables;

namespace EvaluatiesConnector.Infrastructure.Azure.TableEntities;

/// <summary>
/// Stores activity logs for pipeline stage executions.
/// Partitioned by stage and month for efficient querying and analysis.
/// </summary>
public class PipelineActivityEntity : ITableEntity
{
    /// <summary>
    /// Partition key: {Stage}_{yyyy-MM} (e.g., "Discovery_2025-12")
    /// Enables efficient queries by stage and time period.
    /// </summary>
    public string PartitionKey { get; set; } = string.Empty;

    /// <summary>
    /// Row key: {yyyy-MM-ddTHH:mm:ss.fff}_{Guid} for uniqueness and time ordering.
    /// </summary>
    public string RowKey { get; set; } = string.Empty;

    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    // Core activity data
    public string RunId { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public double DurationSeconds { get; set; }

    // Results
    public string Status { get; set; } = string.Empty;
    public int TotalItems { get; set; }
    public int ProcessedItems { get; set; }
    public int FailedItems { get; set; }
    public int SkippedItems { get; set; }

    // Additional metadata
    public string? ErrorMessage { get; set; }
    public string? ErrorDetails { get; set; }
    public string? Configuration { get; set; }
    public string? TriggeredBy { get; set; }
    public string? Environment { get; set; }
}
