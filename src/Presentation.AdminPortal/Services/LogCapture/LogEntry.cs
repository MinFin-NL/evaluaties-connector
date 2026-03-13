namespace EvaluatiesConnector.Presentation.AdminPortal.Services.LogCapture;

/// <summary>
/// Represents a captured log entry for display in the terminal UI.
/// </summary>
public class LogEntry
{
    public int Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string Level { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string? Exception { get; set; }

    public string FormattedTimestamp => Timestamp.ToString("HH:mm:ss");
    
    public string LevelColor => Level switch
    {
        "Critical" => "#FF1744",
        "Error" => "#F44336",
        "Warning" => "#FF9800",
        "Information" => "#2196F3",
        "Debug" => "#9E9E9E",
        "Trace" => "#757575",
        _ => "#FFFFFF"
    };
}
