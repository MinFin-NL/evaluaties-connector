namespace EvaluatiesConnector.Domain.Models;

public class Document
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public DateTime IndexedAt { get; set; } = DateTime.UtcNow;
}

public class CrawledDocument
{
    // Core identifiers
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? AdditionalInfo { get; set; }
    public string SourceUrl { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;

    // Searchable/filterable policy metadata (flattened for Azure Search)
    public string? Status { get; set; }
    public string? ResearchType { get; set; }
    public int? CompletionYear { get; set; }
    public string? Departments { get; set; }
    public string? Chapter { get; set; }
    public string Language { get; set; } = "nl";

    // Dates
    public DateTime CrawledAt { get; set; }
    public DateTime ParsedAt { get; set; }

    // Arrays for faceting/filtering
    public Artifact[] Artifacts { get; set; } = Array.Empty<Artifact>();
}

public class Artifact
{
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string? ContentType { get; set; }
}

public class DiscoveredArtifact
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Uri { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
}