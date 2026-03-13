using System.Text;
using Azure;
using Azure.AI.DocumentIntelligence;
using Azure.Core;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using DomainAnalyzedDocument = EvaluatiesConnector.Domain.Models.AnalyzedDocument;

namespace EvaluatiesConnector.Infrastructure.Azure.AI;

public class DocumentIntelligenceService
{
    /// <summary>
    /// Validates Azure Document Intelligence configuration.
    /// </summary>
    public static ValidationResult Validate(IConfiguration config)
    {
        var endpoint = config["Azure:DocumentIntelligence:Endpoint"];

        if (string.IsNullOrEmpty(endpoint))
            return ValidationResult.Failure("Azure Document Intelligence endpoint not configured. Please set Azure:DocumentIntelligence:Endpoint in appsettings.json");

        // API key is optional – managed identity (DefaultAzureCredential) is used when absent
        return ValidationResult.Success();
    }

    private readonly DocumentIntelligenceClient _client;
    private readonly ILogger<DocumentIntelligenceService> _logger;
    private readonly SemaphoreSlim _rateLimiter;
    private readonly ResiliencePipeline _retryPipeline;
    private readonly ISystemClock _clock;

    public DocumentIntelligenceService(string endpoint, string? apiKey, ISystemClock clock, ILogger<DocumentIntelligenceService> logger, TokenCredential? credential = null)
    {
        _clock = clock;
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(apiKey))
            _client = new DocumentIntelligenceClient(new Uri(endpoint), new AzureKeyCredential(apiKey));
        else if (credential != null)
            _client = new DocumentIntelligenceClient(new Uri(endpoint), credential);
        else
            throw new InvalidOperationException("Either apiKey or TokenCredential must be provided.");

        // Rate limiter: Max 10 concurrent requests (Azure DI limit is 15 TPS)
        _rateLimiter = new SemaphoreSlim(10, 10);

        // Retry pipeline for handling rate limits (429) and transient failures
        _retryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 5,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder().Handle<RequestFailedException>(ex =>
                    ex.Status == 429 || // Rate limit
                    ex.Status == 503 || // Service unavailable
                    ex.Status >= 500), // Server errors
                OnRetry = args =>
                {
                    var exception = args.Outcome.Exception as RequestFailedException;
                    _logger.LogWarning(
                        "Azure Document Intelligence rate limited or failed. Retry {Attempt} after {Delay}s. Status: {Status}",
                        args.AttemptNumber, args.RetryDelay.TotalSeconds, exception?.Status);
                    return ValueTask.CompletedTask;
                }
            })
            .Build();

        _logger.LogInformation(
            "Initialized Azure Document Intelligence client with retry policy for endpoint {Endpoint}", endpoint);
    }

    public async Task<string> ExtractTextAsync(byte[] pdfBytes, CancellationToken ct = default)
    {
        _logger.LogDebug("Extracting text from PDF: {SizeKB} KB", pdfBytes.Length / 1024.0);

        var content = new AnalyzeDocumentContent
        {
            Base64Source = BinaryData.FromBytes(pdfBytes)
        };

        await _rateLimiter.WaitAsync(ct);
        try
        {
            var operation = await _retryPipeline.ExecuteAsync(async token =>
            {
                return await _client.AnalyzeDocumentAsync(
                    WaitUntil.Completed,
                    "prebuilt-read",
                    content,
                    cancellationToken: token);
            }, ct);

            var result = operation.Value;
            _logger.LogInformation("Extracted {CharCount} characters from {PageCount} pages", result.Content.Length,
                result.Pages.Count);

            return result.Content;
        }
        finally
        {
            _rateLimiter.Release();
        }
    }

    /// <summary>
    ///     Analyzes a complete PDF and returns a full AnalyzedDocument with all content, tables, and structure.
    ///     This is the complete analysis result that should be stored in blob storage.
    /// </summary>
    public async Task<(DomainAnalyzedDocument analyzedDoc, List<SemanticChunk> semanticChunks)>
        AnalyzeCompleteDocumentAsync(
            byte[] pdfBytes,
            string evaluationId,
            string evaluationTitle,
            string artifactName,
            string artifactUrl,
            string sourceUrl,
            CancellationToken ct = default)
    {
        _logger.LogInformation("Performing complete document analysis for artifact {ArtifactName} of {EvaluationTitle}", artifactName, evaluationTitle);

        var content = new AnalyzeDocumentContent
        {
            Base64Source = BinaryData.FromBytes(pdfBytes)
        };

        await _rateLimiter.WaitAsync(ct);
        Operation<AnalyzeResult> operation;
        try
        {
            operation = await _retryPipeline.ExecuteAsync(async token =>
            {
                return await _client.AnalyzeDocumentAsync(
                    WaitUntil.Completed,
                    "prebuilt-layout",
                    content,
                    cancellationToken: token);
            }, ct);
        }
        finally
        {
            _rateLimiter.Release();
        }

        var result = operation.Value;

        // Build complete analyzed document
        var analyzedDoc = new DomainAnalyzedDocument
        {
            EvaluationId = evaluationId,
            EvaluationTitle = evaluationTitle,
            ArtifactName = artifactName,
            ArtifactUrl = artifactUrl,
            SourceUrl = sourceUrl,
            AnalyzedAt = _clock.UtcNow,
            PageCount = result.Pages.Count,
            FullText = result.Content,
            Metadata = new Dictionary<string, string>
            {
                ["modelId"] = result.ModelId ?? "prebuilt-layout",
                ["apiVersion"] = result.ApiVersion ?? "unknown",
                ["paragraphCount"] = result.Paragraphs.Count.ToString(),
                ["tableCount"] = result.Tables.Count.ToString()
            }
        };

        // Extract all pages
        foreach (var page in result.Pages)
        {
            var pageContent = new StringBuilder();
            foreach (var line in page.Lines) pageContent.AppendLine(line.Content);

            var wordCount = page.Words?.Count ?? 0;

            analyzedDoc.Pages.Add(new AnalyzedPage
            {
                PageNumber = page.PageNumber,
                Content = pageContent.ToString(),
                LineCount = page.Lines.Count,
                WordCount = wordCount
            });
        }

        // Extract all tables with full structure
        foreach (var table in result.Tables)
        {
            var cells = new List<List<string>>();

            // Build table as 2D array
            for (var row = 0; row < table.RowCount; row++)
            {
                var rowData = new List<string>();
                for (var col = 0; col < table.ColumnCount; col++)
                {
                    var cell = table.Cells.FirstOrDefault(c => c.RowIndex == row && c.ColumnIndex == col);
                    rowData.Add(cell?.Content ?? "");
                }

                cells.Add(rowData);
            }

            var pageNumber = table.BoundingRegions?.FirstOrDefault()?.PageNumber ?? 0;

            analyzedDoc.Tables.Add(new AnalyzedTable
            {
                PageNumber = pageNumber,
                RowCount = table.RowCount,
                ColumnCount = table.ColumnCount,
                Cells = cells,
                Caption = table.Caption?.Content
            });
        }

        // Now extract semantic chunks from the same result
        var semanticChunks = ExtractSemanticChunksFromResult(result);
        analyzedDoc.SemanticChunks = semanticChunks;

        _logger.LogInformation(
            "Complete analysis: {PageCount} pages, {ParagraphCount} paragraphs, {TableCount} tables for artifact {ArtifactName}",
            result.Pages.Count, result.Paragraphs.Count, result.Tables.Count, artifactName);

        return (analyzedDoc, semanticChunks);
    }

    /// <summary>
    ///     Extract semantic chunks from Document Intelligence result (helper method).
    /// </summary>
    private List<SemanticChunk> ExtractSemanticChunksFromResult(AnalyzeResult result)
    {
        var chunks = new List<SemanticChunk>();
        var readingOrder = 0;
        var currentHeaderContext = "";

        // Extract paragraphs
        foreach (var paragraph in result.Paragraphs)
        {
            var allPageNumbers = ExtractPageNumbers(paragraph.BoundingRegions);
            var primaryPage = allPageNumbers.FirstOrDefault(-1);
            var role = paragraph.Role?.ToString() ?? "content";

            if (IsHeaderRole(role)) currentHeaderContext = paragraph.Content.Trim();

            var location = ExtractSimpleBoundingBox(paragraph.BoundingRegions);

            chunks.Add(new SemanticChunk
            {
                Content = paragraph.Content,
                PageNumber = primaryPage,
                AllPageNumbers = allPageNumbers,
                Role = role,
                ContentType = "paragraph",
                ReadingOrder = readingOrder++,
                Confidence = 0.85f,
                HeaderContext = currentHeaderContext,
                SourceElementId = $"para_{readingOrder}",
                Location = location
            });
        }

        // Extract tables
        foreach (var table in result.Tables)
        {
            var allPageNumbers = ExtractPageNumbers(table.BoundingRegions);
            var primaryPage = allPageNumbers.FirstOrDefault(-1);
            var tableContent = ExtractTableContent(table);
            var location = ExtractSimpleBoundingBox(table.BoundingRegions);

            chunks.Add(new SemanticChunk
            {
                Content = tableContent,
                PageNumber = primaryPage,
                AllPageNumbers = allPageNumbers,
                Role = "table",
                ContentType = "table",
                ReadingOrder = readingOrder++,
                Confidence = 0.90f,
                HeaderContext = currentHeaderContext,
                SourceElementId = $"table_{readingOrder}",
                Location = location
            });
        }

        return chunks.OrderBy(c => c.ReadingOrder).ToList();
    }

    // Extract semantic chunks using Document Intelligence's paragraph and table detection
    public async Task<List<SemanticChunk>> ExtractSemanticChunksAsync(byte[] pdfBytes, CancellationToken ct = default)
    {
        _logger.LogDebug("Analyzing document layout for semantic chunking: {SizeKB} KB", pdfBytes.Length / 1024.0);

        var content = new AnalyzeDocumentContent
        {
            Base64Source = BinaryData.FromBytes(pdfBytes)
        };

        await _rateLimiter.WaitAsync(ct);
        Operation<AnalyzeResult> operation;
        try
        {
            operation = await _retryPipeline.ExecuteAsync(async token =>
            {
                return await _client.AnalyzeDocumentAsync(
                    WaitUntil.Completed,
                    "prebuilt-layout",
                    content,
                    cancellationToken: token);
            }, ct);
        }
        finally
        {
            _rateLimiter.Release();
        }

        var result = operation.Value;
        var chunks = new List<SemanticChunk>();
        var readingOrder = 0;
        var currentHeaderContext = "";

        // Extract paragraphs with essential Azure DI data and citation info
        foreach (var paragraph in result.Paragraphs)
        {
            var allPageNumbers = ExtractPageNumbers(paragraph.BoundingRegions);
            var primaryPage = allPageNumbers.FirstOrDefault(-1); // Use -1 as default for missing pages
            var role = paragraph.Role?.ToString() ?? "content";

            // Track header context for citations
            if (IsHeaderRole(role)) currentHeaderContext = paragraph.Content.Trim();

            // Extract location for precise citation
            var location = ExtractSimpleBoundingBox(paragraph.BoundingRegions);

            chunks.Add(new SemanticChunk
            {
                Content = paragraph.Content,
                PageNumber = primaryPage,
                AllPageNumbers = allPageNumbers,
                Role = role,
                ContentType = "paragraph",
                ReadingOrder = readingOrder++,
                Confidence = 0.85f, // Azure DI is very reliable for text extraction
                HeaderContext = currentHeaderContext,
                SourceElementId = $"para_{readingOrder}",
                Location = location
            });
        }

        // Extract tables - critical for policy documents with budget data!
        foreach (var table in result.Tables)
        {
            var allPageNumbers = ExtractPageNumbers(table.BoundingRegions);
            var primaryPage = allPageNumbers.FirstOrDefault(-1); // Use -1 as default for missing pages

            // Extract table content as simple text (no markdown conversion needed for semantic approach)
            var tableContent = ExtractTableContent(table);
            var location = ExtractSimpleBoundingBox(table.BoundingRegions);

            chunks.Add(new SemanticChunk
            {
                Content = tableContent,
                PageNumber = primaryPage,
                AllPageNumbers = allPageNumbers,
                Role = "table",
                ContentType = "table",
                ReadingOrder = readingOrder++,
                Confidence = 0.90f, // Tables are very reliably detected
                HeaderContext = currentHeaderContext,
                SourceElementId = $"table_{readingOrder}",
                Location = location
            });
        }

        _logger.LogInformation(
            "Extracted {ChunkCount} semantic chunks: {ParagraphCount} paragraphs, {TableCount} tables from {PageCount} pages",
            chunks.Count, result.Paragraphs.Count, result.Tables.Count, result.Pages.Count);
        return chunks.OrderBy(c => c.ReadingOrder).ToList();
    }

    private int[] ExtractPageNumbers(IReadOnlyList<BoundingRegion>? boundingRegions)
    {
        if (boundingRegions?.Any() != true)
            return new[] { -1 }; // Use -1 for missing page numbers

        return boundingRegions
            .Select(br => br.PageNumber)
            .Distinct()
            .OrderBy(p => p)
            .ToArray();
    }

    private bool IsHeaderRole(string role)
    {
        return role.Contains("title", StringComparison.OrdinalIgnoreCase) ||
               role.Contains("sectionHeading", StringComparison.OrdinalIgnoreCase);
    }

    private SimpleBoundingBox? ExtractSimpleBoundingBox(IReadOnlyList<BoundingRegion>? boundingRegions)
    {
        if (boundingRegions?.Any() != true) return null;

        var firstRegion = boundingRegions.First();
        if (firstRegion.Polygon?.Any() != true) return null;

        // Azure DI polygon is a flat array of alternating x,y coordinates
        var polygon = firstRegion.Polygon.ToArray();
        if (polygon.Length < 4) return null; // Need at least 2 points (4 values)

        // Extract x,y coordinates from flat array
        var xCoords = new List<float>();
        var yCoords = new List<float>();

        for (var i = 0; i < polygon.Length; i += 2)
            if (i + 1 < polygon.Length)
            {
                xCoords.Add(polygon[i]);
                yCoords.Add(polygon[i + 1]);
            }

        if (!xCoords.Any() || !yCoords.Any()) return null;

        // Calculate bounding box
        var minX = xCoords.Min();
        var minY = yCoords.Min();
        var maxX = xCoords.Max();
        var maxY = yCoords.Max();

        var boundingBox = new SimpleBoundingBox
        {
            X = minX,
            Y = minY,
            Width = maxX - minX,
            Height = maxY - minY,
            Position = DeterminePagePosition(minY, maxY, yCoords.Max())
        };

        return boundingBox;
    }

    private string DeterminePagePosition(float minY, float maxY, float pageHeight)
    {
        var centerY = (minY + maxY) / 2;
        var relativeY = centerY / pageHeight;

        return relativeY switch
        {
            < 0.33f => "top",
            > 0.67f => "bottom",
            _ => "middle"
        };
    }

    /// <summary>
    ///     Extract semantic chunks from multiple PDFs in a batch for improved performance
    /// </summary>
    /// <summary>
    ///     Extract semantic chunks from multiple PDFs in a batch for improved performance
    ///     TODO: Migrate to true Azure Batch API (AnalyzeBatchDocumentsAsync) when blob storage is available
    ///     Current implementation: Concurrent processing with semaphore (good for development/small batches)
    ///     Future implementation: Upload to blob storage and use AnalyzeBatchDocumentsAsync for large-scale processing
    /// </summary>
    public async Task<List<(string documentId, List<SemanticChunk> chunks)>> ExtractSemanticChunksBatchAsync(
        Dictionary<string, byte[]> documents,
        CancellationToken ct = default)
    {
        _logger.LogInformation("Analyzing {DocumentCount} documents in batch for semantic chunking", documents.Count);

        var results = new List<(string documentId, List<SemanticChunk> chunks)>();

        // Process documents concurrently for better performance
        var semaphore = new SemaphoreSlim(3, 3); // Limit to 3 concurrent requests
        var tasks = documents.Select(async doc =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                _logger.LogDebug("Processing document: {DocumentId}", doc.Key);
                var chunks = await ExtractSemanticChunksAsync(doc.Value, ct);
                return (doc.Key, chunks);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing document {DocumentId}", doc.Key);
                return (doc.Key, new List<SemanticChunk>());
            }
            finally
            {
                semaphore.Release();
            }
        });

        results.AddRange(await Task.WhenAll(tasks));

        _logger.LogInformation("Batch processing complete: {DocumentCount} documents processed", results.Count);
        return results;
    }

    /// <summary>
    ///     Extract table content as structured text (no markdown formatting needed)
    /// </summary>
    private string ExtractTableContent(DocumentTable table)
    {
        var content = new StringBuilder();
        content.AppendLine($"Table with {table.RowCount} rows and {table.ColumnCount} columns:");

        // Build a simple text representation
        var rows = new Dictionary<int, Dictionary<int, string>>();

        foreach (var cell in table.Cells)
        {
            if (!rows.ContainsKey(cell.RowIndex))
                rows[cell.RowIndex] = new Dictionary<int, string>();

            rows[cell.RowIndex][cell.ColumnIndex] = cell.Content ?? "";
        }

        // Add each row as structured text
        for (var row = 0; row < table.RowCount; row++)
            if (rows.ContainsKey(row))
            {
                var rowCells = new List<string>();
                for (var col = 0; col < table.ColumnCount; col++)
                {
                    var cellContent = rows[row].GetValueOrDefault(col, "");
                    rowCells.Add(cellContent);
                }

                content.AppendLine(string.Join(" | ", rowCells));
            }

        return content.ToString().Trim();
    }
}