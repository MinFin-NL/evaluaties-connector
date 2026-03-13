namespace EvaluatiesConnector.Application.Ingestion.src.Pipeline;

/// <summary>
/// Unified options for pipeline execution (CLI and Azure Functions).
/// </summary>
public class PipelineOptions
{
    public bool GoldenOnly { get; set; } = false;
    public int Parallelism { get; set; } = 3;
    public bool Force { get; set; } = false;
    public string TriggeredBy { get; set; } = "Manual";
}
