namespace EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;

/// <summary>
///     Result of a sync operation.
/// </summary>
public class SyncResult
{
    /// <summary>
    ///     Number of evaluations added to the index.
    /// </summary>
    public int AddedCount { get; set; }

    /// <summary>
    ///     Number of evaluations updated in the index.
    /// </summary>
    public int UpdatedCount { get; set; }

    /// <summary>
    ///     Number of evaluations deleted from the index.
    /// </summary>
    public int DeletedCount { get; set; }

    /// <summary>
    ///     Number of evaluations that failed to sync.
    /// </summary>
    public int FailedCount { get; set; }

    /// <summary>
    ///     List of evaluation IDs that failed to sync.
    /// </summary>
    public List<string> FailedEvaluationIds { get; set; } = new();

    /// <summary>
    ///     Total number of document chunks indexed.
    /// </summary>
    public int TotalChunksIndexed { get; set; }

    /// <summary>
    ///     Total number of document chunks deleted.
    /// </summary>
    public int TotalChunksDeleted { get; set; }
}
