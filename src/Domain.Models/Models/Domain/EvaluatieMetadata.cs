namespace EvaluatiesConnector.Domain.Domain;

/// <summary>
///     Metadata for a single policy evaluation from the evaluaties.rijksfinancien.nl source
/// </summary>
public class EvaluatieMetadata
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Status { get; set; }
    public string? ResearchType { get; set; }
    public int? CompletionYear { get; set; }
    public string? Departments { get; set; }
    public string? Chapter { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    public string? AdditionalInfo { get; set; }
    public List<string> Artifacts { get; set; } = new();
    public List<string> ParsedDocumentUrls { get; set; } = new();
    public string Language { get; set; } = "nl";
    public DateTime CrawledAt { get; set; }
    public DateTime ParsedAt { get; set; }
}
