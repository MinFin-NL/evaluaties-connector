namespace EvaluatiesConnector.Application.Ingestion.src.Pipeline;

/// <summary>
/// Result of pipeline execution with metrics and error details.
/// </summary>
public class PipelineResult
{
    public bool Success { get; set; }
    public string? FailedStage { get; set; }
    public string? ErrorMessage { get; set; }
    public TimeSpan Duration { get; set; }
    public Dictionary<string, object> Metrics { get; set; } = new();
    
    public static PipelineResult Succeeded(TimeSpan duration, Dictionary<string, object> metrics)
    {
        return new PipelineResult
        {
            Success = true,
            Duration = duration,
            Metrics = metrics
        };
    }
    
    public static PipelineResult Failed(string stage, string error, TimeSpan duration)
    {
        return new PipelineResult
        {
            Success = false,
            FailedStage = stage,
            ErrorMessage = error,
            Duration = duration
        };
    }
}
