using Azure;
using Azure.Core;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;
using EvaluatiesConnector.Domain.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.Index;

public class SearchIndexService
{
    /// <summary>
    /// Validates Azure AI Search configuration.
    /// </summary>
    public static ValidationResult Validate(IConfiguration config)
    {
        var endpoint = config["Azure:Search:Endpoint"];

        if (string.IsNullOrEmpty(endpoint))
            return ValidationResult.Failure("Azure AI Search endpoint not configured. Please set Azure:Search:Endpoint in appsettings.json");

        // API key is optional – managed identity (DefaultAzureCredential) is used when absent
        return ValidationResult.Success();
    }

    /// <summary>
    /// Creates a SearchClient: with the API key when configured, otherwise with the Azure identity.
    /// </summary>
    public static SearchClient CreateSearchClient(IConfiguration config, string indexName, TokenCredential? credential = null)
    {
        var endpoint = new Uri(config["Azure:Search:Endpoint"]!);
        var apiKey = config["Azure:Search:ApiKey"];

        return string.IsNullOrWhiteSpace(apiKey)
            ? new SearchClient(endpoint, indexName, credential ?? AzureCredentialFactory.Default)
            : new SearchClient(endpoint, indexName, new AzureKeyCredential(apiKey));
    }

    private readonly SearchIndexClient _indexClient;
    private readonly string _indexName;
    private readonly ILogger<SearchIndexService> _logger;
    private readonly SearchClient _searchClient;
    private readonly Uri _searchEndpoint;
    private readonly HttpClient _httpClient;

    public SearchIndexService(IConfiguration config, string indexName, ILogger<SearchIndexService> logger, TokenCredential? credential = null)
    {
        _logger = logger;
        _indexName = indexName;

        var searchEndpoint = config["Azure:Search:Endpoint"]!;
        var apiKey = config["Azure:Search:ApiKey"];

        _searchEndpoint = new Uri(searchEndpoint);

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var keyCredential = new AzureKeyCredential(apiKey);
            _indexClient = new SearchIndexClient(_searchEndpoint, keyCredential);
            _searchClient = new SearchClient(_searchEndpoint, _indexName, keyCredential);
        }
        else
        {
            credential ??= AzureCredentialFactory.Default;
            _indexClient = new SearchIndexClient(_searchEndpoint, credential);
            _searchClient = new SearchClient(_searchEndpoint, _indexName, credential);
        }

        _httpClient = new HttpClient();

        _logger.LogInformation("Initialized SearchIndexService for index {IndexName} at endpoint {Endpoint} (ManagedIdentity: {UseMI})",
            _indexName, _searchEndpoint, string.IsNullOrWhiteSpace(apiKey));
    }

    public async Task CreateOrUpdateIndexAsync(SearchIndex index, bool forceRecreate = false)
    {
        try
        {
            if (forceRecreate)
            {
                _logger.LogInformation("Force recreate requested - checking if index exists");
                try
                {
                    await _indexClient.GetIndexAsync(_indexName);
                    _logger.LogInformation("Index {IndexName} exists - attempting deletion for recreation", _indexName);
                    
                    // First, try to delete the index
                    try
                    {
                        await DeleteIndexAsync();
                        _logger.LogInformation("Index {IndexName} deleted successfully", _indexName);
                    }
                    catch (RequestFailedException ex) when (ex.Status == 400 && ex.Message.Contains("knowledge source"))
                    {
                        _logger.LogWarning("Cannot delete index {IndexName} - it's referenced by Knowledge Sources", _indexName);
                
                    }
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    _logger.LogInformation("Index {IndexName} does not exist - will create new", _indexName);
                }
            }
            else
            {
                try
                {
                    await _indexClient.GetIndexAsync(_indexName);
                    _logger.LogInformation("Index {IndexName} exists - updating schema in-place", _indexName);
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    _logger.LogInformation("Index {IndexName} does not exist - will create new", _indexName);
                }
            }

            // Allow index downtime to enable field modifications
            await _indexClient.CreateOrUpdateIndexAsync(index, true);
            _logger.LogInformation("Created or updated index {IndexName}", index.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating index {IndexName}", index.Name);
            throw;
        }
    }

    public async Task DeleteIndexAsync()
    {
        try
        {
            await _indexClient.DeleteIndexAsync(_indexName);
            _logger.LogInformation("Deleted index {IndexName}", _indexName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting index {IndexName}", _indexName);
            throw;
        }
    }

    /// <summary>
    ///     Extract Knowledge Base names from Azure error message.
    ///     Error format: "...knowledge base(s) 'name1, name2' is still referencing..."
    /// </summary>
    private string[] ExtractKnowledgeBaseNamesFromError(string errorMessage)
    {
        try
        {
            // Find text between single quotes after "knowledge base(s)"
            var start = errorMessage.IndexOf("knowledge base(s) '", StringComparison.OrdinalIgnoreCase);
            if (start == -1)
                return Array.Empty<string>();

            start += "knowledge base(s) '".Length;
            var end = errorMessage.IndexOf("'", start);
            if (end == -1)
                return Array.Empty<string>();

            var namesString = errorMessage.Substring(start, end - start);
            return namesString.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                              .Select(n => n.Trim())
                              .Where(n => !string.IsNullOrEmpty(n))
                              .ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parsing Knowledge Base names from error message");
            return Array.Empty<string>();
        }
    }

    /// <summary>
    ///     Extract Knowledge Source names from Azure error message.
    ///     Error format: "...knowledge source(s) 'name1, name2' are still referencing..."
    /// </summary>
    private string[] ExtractKnowledgeSourceNamesFromError(string errorMessage)
    {
        try
        {
            // Find text between single quotes after "knowledge source(s)"
            var start = errorMessage.IndexOf("knowledge source(s) '", StringComparison.OrdinalIgnoreCase);
            if (start == -1)
                return Array.Empty<string>();

            start += "knowledge source(s) '".Length;
            var end = errorMessage.IndexOf("'", start);
            if (end == -1)
                return Array.Empty<string>();

            var namesString = errorMessage.Substring(start, end - start);
            return namesString.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                              .Select(n => n.Trim())
                              .Where(n => !string.IsNullOrEmpty(n))
                              .ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parsing Knowledge Source names from error message");
            return Array.Empty<string>();
        }
    }

    public async Task IndexDocumentsAsync(List<TextChunk> chunks)
    {
        if (chunks.Count == 0)
        {
            _logger.LogWarning("No chunks to index");
            return;
        }

        _logger.LogInformation("Indexing {ChunkCount} chunks into index {IndexName}", chunks.Count, _indexName);

        // Prepare documents for indexing - add indexedAt timestamp and sanitize IDs
        foreach (var chunk in chunks)
        {
            if (chunk.EnrichedAt == null)
                chunk.EnrichedAt = DateTimeOffset.UtcNow;
            
            // Sanitize IDs to ensure they're valid for Azure Search
            var originalId = chunk.Id;
            chunk.Id = SanitizeDocumentId(chunk.Id);
            chunk.ChunkId = SanitizeDocumentId(chunk.ChunkId);
            chunk.EvaluationId = SanitizeDocumentId(chunk.EvaluationId);
            
            if (originalId != chunk.Id)
            {
                _logger.LogDebug("Sanitized chunk ID from '{OriginalId}' to '{SanitizedId}'", originalId, chunk.Id);
            }
        }

        const int batchSize = 1000;
        var totalBatches = (int)Math.Ceiling(chunks.Count / (double)batchSize);

        for (var i = 0; i < totalBatches; i++)
        {
            var batch = chunks.Skip(i * batchSize).Take(batchSize).ToList();

            try
            {
                // Convert TextChunk to search document with proper elements mapping
                var searchDocuments = batch.Select(chunk => new
                {
                    id = chunk.Id,
                    chunkId = chunk.ChunkId,
                    title = chunk.EvaluationTitle,
                    evaluationId = chunk.EvaluationId,
                    artifactName = chunk.ArtifactName,
                    sourceUrl = chunk.SourceUrl,
                    artifactUrl = chunk.ArtifactUrl,
                    chunkIndex = chunk.ChunkIndex,
                    contentChunk = chunk.ContentChunk,
                    contentVector = chunk.ContentVector,
                    embeddingModel = chunk.EmbeddingModel,
                    embeddingDimensions = chunk.EmbeddingDimensions,
                    pageNumbers = chunk.PageNumbers,
                    section = chunk.Section,
                    heading = chunk.Heading,
                    semanticRole = chunk.SemanticRole,
                    organizations = chunk.Organizations,
                    locations = chunk.Locations,
                    persons = chunk.Persons,
                    dates = chunk.Dates,
                    evaluationTitle = chunk.EvaluationTitle,
                    status = chunk.Status,
                    researchType = chunk.ResearchType,
                    completionYear = chunk.CompletionYear,
                    departments = chunk.Departments,
                    chapter = chunk.Chapter,
                    parsedDocumentUrl = chunk.ParsedDocumentUrl,
                    language = chunk.Language,
                    enrichedAt = chunk.EnrichedAt,
                    indexedAt = DateTimeOffset.UtcNow,
                    semanticElements = chunk.ElementsForIndex // Map elements as string collection
                }).ToArray();

                var actions = searchDocuments.Select(doc => IndexDocumentsAction.Upload(doc)).ToArray();
                var indexBatch = IndexDocumentsBatch.Create(actions);
                await _searchClient.IndexDocumentsAsync(indexBatch);
                _logger.LogDebug("Batch {BatchNumber}/{TotalBatches}: Uploaded {DocumentCount} documents", i + 1,
                    totalBatches, batch.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Batch {BatchNumber}/{TotalBatches} failed", i + 1, totalBatches);
                throw;
            }
        }

        _logger.LogInformation("Successfully indexed {ChunkCount} chunks into index {IndexName}", chunks.Count,
            _indexName);
    }

    /// <summary>
    ///     Sanitize document ID to comply with Azure Search requirements.
    ///     Keys can only contain letters, digits, underscore (_), dash (-), or equal sign (=).
    /// </summary>
    private static string SanitizeDocumentId(string id)
    {
        if (string.IsNullOrEmpty(id))
            return Guid.NewGuid().ToString();
        
        // Decode URL encoding first (e.g., %20 -> space, %02 -> control char)
        id = Uri.UnescapeDataString(id);
        
        // Replace common special characters with readable alternatives
        id = id
            .Replace(" ", "-")
            .Replace("_", "-")
            .Replace("&", "and")
            .Replace("+", "plus");
        
        // Replace invalid characters with dash (Azure Search allows: letters, digits, _, -, =)
        id = System.Text.RegularExpressions.Regex.Replace(id, @"[^a-zA-Z0-9_\-=]", "-");
        
        // Remove consecutive dashes
        id = System.Text.RegularExpressions.Regex.Replace(id, @"-+", "-");
        
        // Trim dashes from start/end and lowercase
        id = id.Trim('-').ToLowerInvariant();
        
        return string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString() : id;
    }

    public async Task<long> GetDocumentCountAsync()
    {
        try
        {
            var searchOptions = new SearchOptions
            {
                IncludeTotalCount = true,
                Size = 0
            };

            var results = await _searchClient.SearchAsync<SearchDocument>("*", searchOptions);
            var count = results.Value.TotalCount ?? 0;
            _logger.LogDebug("Retrieved document count: {Count} documents in index {IndexName}", count, _indexName);
            return count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting document count for index {IndexName}", _indexName);
            return 0;
        }
    }
}