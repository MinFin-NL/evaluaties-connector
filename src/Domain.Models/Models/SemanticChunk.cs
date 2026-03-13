namespace EvaluatiesConnector.Domain.Models;

public class SemanticChunk
{
    /// <summary>
    ///     The text content of this semantic chunk
    /// </summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>
    ///     Primary page number where this content appears
    /// </summary>
    public int PageNumber { get; set; }

    /// <summary>
    ///     All page numbers if content spans multiple pages
    /// </summary>
    public int[] AllPageNumbers { get; set; } = Array.Empty<int>();

    /// <summary>
    ///     Azure Document Intelligence semantic role (title, sectionHeading, table, content, etc.)
    /// </summary>
    public string Role { get; set; } = "content";

    /// <summary>
    ///     Content type (paragraph, table, figure)
    /// </summary>
    public string ContentType { get; set; } = "paragraph";

    /// <summary>
    ///     Reading order position in the document (for proper sequence)
    /// </summary>
    public int ReadingOrder { get; set; }

    /// <summary>
    ///     Confidence score from Azure Document Intelligence (optional)
    /// </summary>
    public float? Confidence { get; set; }

    /// <summary>
    ///     Header context for this chunk (nearest preceding header for citation)
    /// </summary>
    public string? HeaderContext { get; set; }

    /// <summary>
    ///     Azure DI paragraph or table ID for precise citation
    /// </summary>
    public string? SourceElementId { get; set; }

    /// <summary>
    ///     Simple bounding box for location on page (for precise citation)
    /// </summary>
    public SimpleBoundingBox? Location { get; set; }
}

public class SimpleBoundingBox
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }

    /// <summary>
    ///     Page-relative position description (e.g., "top-left", "middle", "bottom-right")
    /// </summary>
    public string? Position { get; set; }
}