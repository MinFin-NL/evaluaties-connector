using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.HealthChecks;

public static class LoggerExtensions
{
    // Search operation logging
    public static void LogSearchStarted(this ILogger logger, string query, int maxResults)
    {
        logger.LogInformation(EventIds.SearchStarted,
            "Starting search operation with query: '{Query}', maxResults: {MaxResults}",
            query, maxResults);
    }

    public static void LogSearchCompleted(this ILogger logger, string query, int resultCount, long durationMs)
    {
        logger.LogInformation(EventIds.SearchCompleted,
            "Search completed for query: '{Query}'. Results: {ResultCount}, Duration: {Duration}ms",
            query, resultCount, durationMs);
    }

    public static void LogSearchFailed(this ILogger logger, string query, Exception exception)
    {
        logger.LogError(EventIds.SearchFailed, exception,
            "Search failed for query: '{Query}'", query);
    }

    // Embedding operation logging
    public static void LogEmbeddingStarted(this ILogger logger, int textLength)
    {
        logger.LogDebug(EventIds.EmbeddingStarted,
            "Starting embedding generation for text of length: {TextLength}", textLength);
    }

    public static void LogEmbeddingCompleted(this ILogger logger, int textLength, int embeddingDimension,
        long durationMs)
    {
        logger.LogInformation(EventIds.EmbeddingCompleted,
            "Embedding generated for text length: {TextLength}. Dimension: {EmbeddingDimension}, Duration: {Duration}ms",
            textLength, embeddingDimension, durationMs);
    }

    public static void LogEmbeddingFailed(this ILogger logger, int textLength, Exception exception)
    {
        logger.LogError(EventIds.EmbeddingFailed, exception,
            "Embedding generation failed for text length: {TextLength}", textLength);
    }

    // Document processing logging
    public static void LogDocumentProcessingStarted(this ILogger logger, string fileName, long fileSizeBytes)
    {
        logger.LogInformation(EventIds.DocumentProcessingStarted,
            "Starting document processing for file: '{FileName}', Size: {FileSizeBytes} bytes",
            fileName, fileSizeBytes);
    }

    public static void LogDocumentProcessingCompleted(this ILogger logger, string fileName, int pageCount,
        int chunkCount, long durationMs)
    {
        logger.LogInformation(EventIds.DocumentProcessingCompleted,
            "Document processing completed for file: '{FileName}'. Pages: {PageCount}, Chunks: {ChunkCount}, Duration: {Duration}ms",
            fileName, pageCount, chunkCount, durationMs);
    }

    public static void LogDocumentProcessingFailed(this ILogger logger, string fileName, Exception exception)
    {
        logger.LogError(EventIds.DocumentProcessingFailed, exception,
            "Document processing failed for file: '{FileName}'", fileName);
    }

    // Indexing operation logging
    public static void LogIndexingStarted(this ILogger logger, int documentCount)
    {
        logger.LogInformation(EventIds.IndexingStarted,
            "Starting indexing operation for {DocumentCount} documents", documentCount);
    }

    public static void LogIndexingCompleted(this ILogger logger, int documentCount, long durationMs)
    {
        logger.LogInformation(EventIds.IndexingCompleted,
            "Indexing completed for {DocumentCount} documents. Duration: {Duration}ms",
            documentCount, durationMs);
    }

    public static void LogIndexingFailed(this ILogger logger, int documentCount, Exception exception)
    {
        logger.LogError(EventIds.IndexingFailed, exception,
            "Indexing failed for {DocumentCount} documents", documentCount);
    }

    // Define log event IDs for consistent structured logging
    public static class EventIds
    {
        public static readonly EventId SearchStarted = new(1001, "SearchStarted");
        public static readonly EventId SearchCompleted = new(1002, "SearchCompleted");
        public static readonly EventId SearchFailed = new(1003, "SearchFailed");

        public static readonly EventId EmbeddingStarted = new(2001, "EmbeddingStarted");
        public static readonly EventId EmbeddingCompleted = new(2002, "EmbeddingCompleted");
        public static readonly EventId EmbeddingFailed = new(2003, "EmbeddingFailed");

        public static readonly EventId DocumentProcessingStarted = new(3001, "DocumentProcessingStarted");
        public static readonly EventId DocumentProcessingCompleted = new(3002, "DocumentProcessingCompleted");
        public static readonly EventId DocumentProcessingFailed = new(3003, "DocumentProcessingFailed");

        public static readonly EventId IndexingStarted = new(4001, "IndexingStarted");
        public static readonly EventId IndexingCompleted = new(4002, "IndexingCompleted");
        public static readonly EventId IndexingFailed = new(4003, "IndexingFailed");
    }
}

public class PerformanceTracker : IDisposable
{
    private readonly Action<long> _onComplete;
    private readonly Stopwatch _stopwatch;

    public PerformanceTracker(Action<long> onComplete)
    {
        _onComplete = onComplete;
        _stopwatch = Stopwatch.StartNew();
    }

    public void Dispose()
    {
        _stopwatch.Stop();
        _onComplete(_stopwatch.ElapsedMilliseconds);
    }
}

public static class PerformanceTracking
{
    public static PerformanceTracker TrackSearchOperation(ILogger logger, string query, int maxResults)
    {
        logger.LogSearchStarted(query, maxResults);
        return new PerformanceTracker(duration =>
            logger.LogSearchCompleted(query, 0, duration)); // ResultCount will be updated separately
    }

    public static PerformanceTracker TrackEmbeddingOperation(ILogger logger, int textLength)
    {
        logger.LogEmbeddingStarted(textLength);
        return new PerformanceTracker(duration =>
            logger.LogEmbeddingCompleted(textLength, 0, duration)); // Dimension will be updated separately
    }

    public static PerformanceTracker TrackDocumentProcessing(ILogger logger, string fileName, long fileSizeBytes)
    {
        logger.LogDocumentProcessingStarted(fileName, fileSizeBytes);
        return new PerformanceTracker(duration =>
            logger.LogDocumentProcessingCompleted(fileName, 0, 0, duration)); // Counts will be updated separately
    }
}