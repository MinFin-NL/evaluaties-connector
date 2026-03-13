using System.Text.Json.Serialization;

namespace EvaluatiesConnector.Domain.Models;

/// <summary>
///     Represents a complete analyzed document stored in blob storage.
///     This contains the full Document Intelligence analysis result for a single PDF.
/// </summary>
public class AnalyzedDocument
{
    [JsonPropertyName("evaluationId")] public string EvaluationId { get; set; } = string.Empty;

    [JsonPropertyName("evaluationTitle")] public string EvaluationTitle { get; set; } = string.Empty;

    [JsonPropertyName("artifactName")] public string ArtifactName { get; set; } = string.Empty;

    [JsonPropertyName("artifactUrl")] public string ArtifactUrl { get; set; } = string.Empty;

    [JsonPropertyName("sourceUrl")] public string SourceUrl { get; set; } = string.Empty;

    [JsonPropertyName("analyzedAt")] public DateTimeOffset AnalyzedAt { get; set; }

    [JsonPropertyName("pageCount")] public int PageCount { get; set; }

    [JsonPropertyName("fullText")] public string FullText { get; set; } = string.Empty;

    [JsonPropertyName("pages")] public List<AnalyzedPage> Pages { get; set; } = new();

    [JsonPropertyName("tables")] public List<AnalyzedTable> Tables { get; set; } = new();

    [JsonPropertyName("semanticChunks")] public List<SemanticChunk> SemanticChunks { get; set; } = new();

    [JsonPropertyName("metadata")] public Dictionary<string, string> Metadata { get; set; } = new();
}

public class AnalyzedPage
{
    [JsonPropertyName("pageNumber")] public int PageNumber { get; set; }

    [JsonPropertyName("content")] public string Content { get; set; } = string.Empty;

    [JsonPropertyName("lineCount")] public int LineCount { get; set; }

    [JsonPropertyName("wordCount")] public int WordCount { get; set; }
}

public class AnalyzedTable
{
    [JsonPropertyName("pageNumber")] public int PageNumber { get; set; }

    [JsonPropertyName("rowCount")] public int RowCount { get; set; }

    [JsonPropertyName("columnCount")] public int ColumnCount { get; set; }

    [JsonPropertyName("cells")] public List<List<string>> Cells { get; set; } = new();

    [JsonPropertyName("caption")] public string? Caption { get; set; }
}