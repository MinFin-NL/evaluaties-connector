using Azure.Core;
using EvaluatiesConnector.Infrastructure.Azure;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Postgres;
using EvaluatiesConnector.Application.Query.DiscoverEvaluaties;
using EvaluatiesConnector.Application.Query.SearchDocuments;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace EvaluatiesConnector.Application.Query.Common.Factories;

/// <summary>
/// Factory for creating search-related services with validated configuration.
/// Centralizes service instantiation for CLI, MCP, and Function Apps.
/// Search runs against PostgreSQL (pgvector + Dutch full-text); embeddings still come
/// from Azure OpenAI (API key or DefaultAzureCredential).
/// </summary>
public class SearchServiceFactory
{
    private readonly IConfiguration _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TokenCredential _credential;
    private readonly Lazy<NpgsqlDataSource> _dataSource;

    public SearchServiceFactory(IConfiguration config, ILoggerFactory loggerFactory, TokenCredential? credential = null)
    {
        _config = config;
        _loggerFactory = loggerFactory;
        _credential = credential ?? AzureCredentialFactory.Default;
        _dataSource = new Lazy<NpgsqlDataSource>(() => PostgresDataSourceFactory.Create(_config));
    }

    /// <summary>
    /// Creates the store for the document_chunks (content) table.
    /// </summary>
    public DocumentChunkStore CreateDocumentChunkStore()
    {
        return new DocumentChunkStore(_dataSource.Value, _loggerFactory.CreateLogger<DocumentChunkStore>());
    }

    /// <summary>
    /// Creates the store for the evaluaties (metadata) table.
    /// </summary>
    public EvaluatieMetadataStore CreateEvaluatieMetadataStore()
    {
        return new EvaluatieMetadataStore(_dataSource.Value, _loggerFactory.CreateLogger<EvaluatieMetadataStore>());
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
    /// Creates SearchDocumentsExecutor with the configured chunk store.
    /// </summary>
    public SearchDocumentsExecutor CreateSearchExecutor()
    {
        var chunkStore = CreateDocumentChunkStore();
        // Also wire the evaluaties (metadata) store so the ministry filter can resolve
        // multi-chapter matches via the chapter column on that table.
        var metadataStore = CreateEvaluatieMetadataStore();
        var logger = _loggerFactory.CreateLogger<SearchDocumentsExecutor>();

        return new SearchDocumentsExecutor(chunkStore, logger, metadataStore);
    }

    /// <summary>
    /// Creates DiscoverEvaluatiesExecutor with the configured stores and embedding service.
    /// </summary>
    public DiscoverEvaluatiesExecutor CreateDiscoverExecutor()
    {
        var metadataStore = CreateEvaluatieMetadataStore();
        var chunkStore = CreateDocumentChunkStore();
        var embeddingService = CreateEmbeddingService();
        var logger = _loggerFactory.CreateLogger<DiscoverEvaluatiesExecutor>();

        return new DiscoverEvaluatiesExecutor(
            metadataStore,
            chunkStore,
            embeddingService,
            logger);
    }
}
