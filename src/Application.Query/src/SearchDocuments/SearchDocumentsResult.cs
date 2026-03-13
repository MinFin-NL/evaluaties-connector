namespace EvaluatiesConnector.Application.Query.SearchDocuments;

/// <summary>
///     Result from searching evaluation content. Protocol-agnostic model.
/// </summary>
public class SearchDocumentsResult
{
    public List<EvaluatieSearchResult> Results { get; set; } = new();
    public string Message { get; set; } = string.Empty;
    public int TotalResults { get; set; }
}

/// <summary>
///     Individual search result from an evaluation document chunk.
///     Contains content, metadata, and rich citation information.
/// </summary>
public class EvaluatieSearchResult
{
    public string ChunkId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public string ArtifactUrl { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public List<int> PageNumbers { get; set; } = new();
    public List<string> Organizations { get; set; } = new();
    public List<string> Locations { get; set; } = new();
    public List<string> Persons { get; set; } = new();
    public List<string> Dates { get; set; } = new();
    public string ResearchType { get; set; } = string.Empty;
    public string EvaluationId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;

    // Rich metadata fields
    public string EvaluationTitle { get; set; } = string.Empty;
    public string ArtifactName { get; set; } = string.Empty;
    public string Section { get; set; } = string.Empty;
    public string Heading { get; set; } = string.Empty;
    public string SemanticRole { get; set; } = string.Empty;
    public string Departments { get; set; } = string.Empty;
    public int? CompletionYear { get; set; }
    public string Chapter { get; set; } = string.Empty;
    public int ChunkIndex { get; set; }
    public List<string> SemanticElements { get; set; } = new();

    // Blob storage URL for complete document analysis
    public string? ParsedDocumentUrl { get; set; }

    public float Score { get; set; }
    public float? RerankerScore { get; set; }

    // Convenience property for all entities combined
    public List<string> AllEntities => Organizations.Concat(Locations).Concat(Persons).Concat(Dates).ToList();

    // Convenience property for display
    public string PageRange => PageNumbers.Count switch
    {
        0 => "",
        1 => PageNumbers[0].ToString(),
        _ => $"{PageNumbers.Min()}-{PageNumbers.Max()}"
    };
}