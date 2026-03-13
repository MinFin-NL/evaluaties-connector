namespace EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;

/// <summary>
///     Configuration options for indexing operations to Azure AI Search.
/// </summary>
public class IndexingOptions
{
    /// <summary>
    ///     Path to the base directory containing documents or evaluaties to index.
    ///     Default: "../.output"
    /// </summary>
    public string DocumentsPath { get; set; } = "../.output";

    /// <summary>
    ///     Number of documents to batch together for upload to Azure Search.
    ///     Default: 1000
    /// </summary>
    public int BatchSize { get; set; } = 1000;

    /// <summary>
    ///     Whether to continue processing if individual document indexing fails.
    ///     Default: true (log errors but continue)
    /// </summary>
    public bool ContinueOnError { get; set; } = true;
}