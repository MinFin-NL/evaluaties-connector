namespace EvaluatiesConnector.Presentation.AdminPortal.Models;

public class PipelineStageViewModel
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Order { get; set; }
    public bool IsSelected { get; set; }
    public StageStatus Status { get; set; } = StageStatus.Idle;
    public string? StatusMessage { get; set; }
    public TimeSpan? Duration { get; set; }
    public bool HasOptions { get; set; }
    public bool OptionsExpanded { get; set; }
    
    // Progress tracking
    public int ProcessedCount { get; set; }
    public int TotalCount { get; set; }
    public double Progress => TotalCount > 0 ? (ProcessedCount * 100.0 / TotalCount) : 0;
    
    // Stage-specific options
    public StageOptionsViewModel Options { get; set; } = new();
}

public enum StageStatus
{
    Idle,
    Pending,
    Running,
    Completed,
    Failed,
    Skipped
}

public class StageOptionsViewModel
{
    // Discovery options
    public bool GoldenOnly { get; set; } = false;
    
    // Ingestion, Extraction, Generation options
    public int Parallelism { get; set; } = 3;
    public bool ForceReprocess { get; set; } = false;
}
