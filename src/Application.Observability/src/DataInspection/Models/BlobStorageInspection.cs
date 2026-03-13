namespace EvaluatiesConnector.Application.Observability.DataInspection.Models;

/// <summary>
/// Snapshot of Blob Storage state for data inspection.
/// Organizes blobs into a hierarchical structure by evaluation ID.
/// </summary>
public class BlobStorageInspection
{
    public required Dictionary<string, List<string>> FolderStructure { get; init; }
    public int TotalFiles { get; init; }
    public int TotalFolders => FolderStructure.Count;
}

/// <summary>
/// Tree node for hierarchical blob display.
/// </summary>
public class BlobTreeNode
{
    public required string Name { get; init; }
    public bool IsFolder { get; init; }
    public int FileCount { get; init; }
    public HashSet<BlobTreeNode> Children { get; init; } = new();
    public bool IsExpanded { get; set; } = false;
}
