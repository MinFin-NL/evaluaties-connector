namespace EvaluatiesConnector.Domain.Models;

/// <summary>
/// Domain model for pipeline activity tracking.
/// </summary>
public class PipelineActivity
{
    public string RunId { get; set; } = string.Empty;
    public string Stage { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public double DurationSeconds { get; set; }

    public string Status { get; set; } = string.Empty;
    public int TotalItems { get; set; }
    public int ProcessedItems { get; set; }
    public int FailedItems { get; set; }
    public int SkippedItems { get; set; }

    public string? ErrorMessage { get; set; }
    public string? ErrorDetails { get; set; }
    public string? Configuration { get; set; }
    public string? TriggeredBy { get; set; }
    public string? Environment { get; set; }
}

/// <summary>
/// Activity status constants.
/// </summary>
public static class ActivityStatus
{
    public const string Running = "Running";
    public const string Success = "Success";
    public const string Failed = "Failed";
    public const string PartialSuccess = "PartialSuccess";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// Pipeline stage names.
/// </summary>
public static class PipelineStage
{
    public const string Discovery = "Discovery";
    public const string Ingestion = "Ingestion";
    public const string Extraction = "Extraction";
    public const string Generation = "Generation";
    public const string Indexing = "Indexing";
}
