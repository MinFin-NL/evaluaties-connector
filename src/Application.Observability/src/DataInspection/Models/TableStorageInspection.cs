using Azure.Data.Tables;

namespace EvaluatiesConnector.Application.Observability.DataInspection.Models;

/// <summary>
/// Snapshot of Table Storage state for data inspection.
/// </summary>
public class TableStorageInspection
{
    public required List<TableEntity> StateEntities { get; init; }
    public required List<TableEntity> DiscoveryEntities { get; init; }
    public int TotalStateEntities => StateEntities.Count;
    public int TotalDiscoveryEntities => DiscoveryEntities.Count;
}
