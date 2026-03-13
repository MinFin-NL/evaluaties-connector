namespace EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;

/// <summary>
///     Options for configuring the sync process.
/// </summary>
public class SyncOptions
{
    /// <summary>
    ///     Force re-sync all evaluations, ignoring IndexedAt timestamp.
    ///     Default: false (only sync evaluations with IndexedAt = null).
    /// </summary>
    public bool ForceFull { get; set; }
}
