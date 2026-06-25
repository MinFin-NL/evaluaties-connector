using Azure;
using Azure.Core;
using Azure.Search.Documents;
using EvaluatiesConnector.Infrastructure.Azure;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Application.Query.DiscoverEvaluaties;
using EvaluatiesConnector.Application.Query.SearchDocuments;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Query.Common.Factories;

/// <summary>
/// Factory for creating search-related services with validated configuration.
/// Centralizes service instantiation for CLI, MCP, and Function Apps.
/// Supports key-optional auth: uses API keys when configured, falls back to DefaultAzureCredential.
/// </summary>
public class SearchServiceFactory
{
    private readonly IConfiguration _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TokenCredential _credential;

    public SearchServiceFactory(IConfiguration config, ILoggerFactory loggerFactory, TokenCredential? credential = null)
    {
        _config = config;
        _loggerFactory = loggerFactory;
        _credential = credential ?? AzureCredentialFactory.Default;
    }

    /// <summary>
    /// Creates SearchClient for documents index.
    /// </summary>
    public SearchClient CreateDocumentsSearchClient()
    {
        var validation = SearchIndexService.Validate(_config);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.ErrorMessage);

        var endpoint = _config["Azure:Search:Endpoint"]!;
        var apiKey = _config["Azure:Search:ApiKey"];
        var indexName = _config["Azure:Search:DocumentsIndexName"] ?? "documents-index";

        if (!string.IsNullOrEmpty(apiKey))
            return new SearchClient(new Uri(endpoint), indexName, new AzureKeyCredential(apiKey));
        
        return new SearchClient(new Uri(endpoint), indexName, _credential);
    }

    /// <summary>
    /// Creates SearchClient for evaluaties index.
    /// </summary>
    public SearchClient CreateEvaluatiesSearchClient()
    {
        var validation = SearchIndexService.Validate(_config);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.ErrorMessage);

        var endpoint = _config["Azure:Search:Endpoint"]!;
        var apiKey = _config["Azure:Search:ApiKey"];
        var indexName = _config["Azure:Search:EvaluatiesIndexName"] ?? "beleidsevaluaties-evaluaties";

        if (!string.IsNullOrEmpty(apiKey))
            return new SearchClient(new Uri(endpoint), indexName, new AzureKeyCredential(apiKey));
        
        return new SearchClient(new Uri(endpoint), indexName, _credential);
    }

    /// <summary>
    /// Creates Azure OpenAI embedding service for semantic search.
    /// </summary>
    public OpenAIEmbeddingService CreateEmbeddingService()
    {
        var validation = OpenAIEmbeddingService.Validate(_config);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.ErrorMessage);

        var endpoint = _config["Azure:OpenAI:Endpoint"]!;
        var apiKey = _config["Azure:OpenAI:ApiKey"];
        var deployment = _config["Azure:OpenAI:EmbeddingDeploymentName"]!;
        var logger = _loggerFactory.CreateLogger<OpenAIEmbeddingService>();

        return new OpenAIEmbeddingService(endpoint, apiKey, deployment, logger, _credential);
    }

    /// <summary>
    /// Creates SearchDocumentsExecutor with configured search client.
    /// </summary>
    public SearchDocumentsExecutor CreateSearchExecutor()
    {
        var searchClient = CreateDocumentsSearchClient();
        // Also wire the evaluaties (metadata) client so the ministry filter can resolve
        // multi-chapter matches via the searchable 'chapter' field on that index.
        var evaluatiesClient = CreateEvaluatiesSearchClient();
        var logger = _loggerFactory.CreateLogger<SearchDocumentsExecutor>();

        return new SearchDocumentsExecutor(searchClient, logger, evaluatiesClient);
    }

    /// <summary>
    /// Creates DiscoverEvaluatiesExecutor with configured search clients and embedding service.
    /// </summary>
    public DiscoverEvaluatiesExecutor CreateDiscoverExecutor()
    {
        var evaluatiesClient = CreateEvaluatiesSearchClient();
        var documentsClient = CreateDocumentsSearchClient();
        var embeddingService = CreateEmbeddingService();
        var logger = _loggerFactory.CreateLogger<DiscoverEvaluatiesExecutor>();

        return new DiscoverEvaluatiesExecutor(
            evaluatiesClient,
            documentsClient,
            embeddingService,
            logger);
    }
}
