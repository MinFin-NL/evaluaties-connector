namespace EvaluatiesConnector.Application.Observability.DataInspection.Models;

/// <summary>
/// Snapshot of Search Index statistics for data inspection.
/// </summary>
public class SearchIndexInspection
{
    public required string EvaluatiesIndexName { get; init; }
    public required long EvaluatiesDocumentCount { get; init; }
    
    public required string DocumentsIndexName { get; init; }
    public required long DocumentsDocumentCount { get; init; }
}
