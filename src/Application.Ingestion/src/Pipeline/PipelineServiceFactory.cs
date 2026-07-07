using Azure.Core;
using EvaluatiesConnector.Infrastructure.Azure;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Services;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Postgres;
using EvaluatiesConnector.Common;
using Npgsql;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EvaluationDiscovery;
using EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EntityExtraction;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EmbeddingGeneration;
using EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Pipeline;

/// <summary>
/// Factory for creating pipeline services with validated configuration.
/// Centralizes service instantiation for CLI, MCP, and Function Apps.
/// Supports key-optional auth: uses API keys when configured, falls back to DefaultAzureCredential.
/// </summary>
public class PipelineServiceFactory
{
    private readonly IConfiguration _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ISystemClock _clock;
    private readonly TokenCredential _credential;
    private readonly Lazy<NpgsqlDataSource> _dataSource;

    public PipelineServiceFactory(IConfiguration config, ILoggerFactory loggerFactory, ISystemClock? clock = null, TokenCredential? credential = null)
    {
        _config = config;
        _loggerFactory = loggerFactory;
        _clock = clock ?? new SystemClock();
        _credential = credential ?? AzureCredentialFactory.Default;
        _dataSource = new Lazy<NpgsqlDataSource>(() => PostgresDataSourceFactory.Create(_config));
    }

    /// <summary>
    /// Creates the PostgreSQL schema manager for the search tables.
    /// </summary>
    public PostgresSchemaManager CreateSchemaManager()
    {
        return new PostgresSchemaManager(_dataSource.Value, _loggerFactory.CreateLogger<PostgresSchemaManager>());
    }

    /// <summary>
    /// Creates the PostgreSQL store for document chunks (content search).
    /// </summary>
    public DocumentChunkStore CreateDocumentChunkStore()
    {
        return new DocumentChunkStore(_dataSource.Value, _loggerFactory.CreateLogger<DocumentChunkStore>());
    }

    /// <summary>
    /// Creates the PostgreSQL store for evaluatie metadata.
    /// </summary>
    public EvaluatieMetadataStore CreateEvaluatieMetadataStore()
    {
        return new EvaluatieMetadataStore(_dataSource.Value, _loggerFactory.CreateLogger<EvaluatieMetadataStore>());
    }

    /// <summary>
    /// Creates Azure Blob Storage service for pipeline container.
    /// Validates configuration and ensures container exists.
    /// </summary>
    public async Task<EvaluationStorageService> CreateStorageServiceAsync()
    {
        var validation = BlobStorageService.Validate(_config);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.ErrorMessage);

        var connectionString = _config["Azure:Storage:ConnectionString"];
        var accountName = _config["Azure:Storage:AccountName"];
        var container = _config["Azure:Storage:PipelineContainer"]!;
        
        // Create infrastructure BlobStorageService
        var blobLogger = _loggerFactory.CreateLogger<BlobStorageService>();
        var blobStorage = new BlobStorageService(connectionString, container, blobLogger, accountName, _credential);
        await blobStorage.EnsureContainerExistsAsync();
        
        // Create table service for metadata
        var tableService = CreateMetadataTableService();
        
        // Create domain-specific EvaluationStorageService using infrastructure
        var evalLogger = _loggerFactory.CreateLogger<EvaluationStorageService>();
        return new EvaluationStorageService(blobStorage, tableService, evalLogger);
    }

    /// <summary>
    /// Creates Azure Table Storage service for evaluation metadata.
    /// </summary>
    public EvaluationMetadataTableService CreateMetadataTableService()
    {
        var connectionString = _config["Azure:Storage:ConnectionString"];
        var accountName = _config["Azure:Storage:AccountName"];
        var metadataTableName = _config["Azure:Storage:MetadataTableName"] ?? "Evaluations";
        var logger = _loggerFactory.CreateLogger<EvaluationMetadataTableService>();
        
        return new EvaluationMetadataTableService(connectionString, metadataTableName, logger, accountName, _credential);
    }

    /// <summary>
    /// Creates Azure Table Storage service for pipeline activity logging.
    /// </summary>
    public PipelineActivityLogService CreateActivityLogService()
    {
        var connectionString = _config["Azure:Storage:ConnectionString"];
        var accountName = _config["Azure:Storage:AccountName"];
        var tableName = _config["Azure:Storage:ActivityLogTableName"] ?? "PipelineActivity";
        var logger = _loggerFactory.CreateLogger<PipelineActivityLogService>();
        
        return new PipelineActivityLogService(connectionString, tableName, logger, accountName, _credential);
    }

    /// <summary>
    /// Creates Azure Document Intelligence service for PDF analysis.
    /// </summary>
    public DocumentIntelligenceService CreateDocumentIntelligenceService()
    {
        var validation = DocumentIntelligenceService.Validate(_config);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.ErrorMessage);

        var endpoint = _config["Azure:DocumentIntelligence:Endpoint"]!;
        var apiKey = _config["Azure:DocumentIntelligence:ApiKey"];
        var logger = _loggerFactory.CreateLogger<DocumentIntelligenceService>();
        
        return new DocumentIntelligenceService(endpoint, apiKey, _clock, logger, _credential);
    }

    /// <summary>
    /// Creates Azure Text Analytics service for entity extraction.
    /// </summary>
    public TextAnalyticsService CreateTextAnalyticsService()
    {
        var validation = TextAnalyticsService.Validate(_config);
        if (!validation.IsValid)
            throw new InvalidOperationException(validation.ErrorMessage);

        var endpoint = _config["Azure:TextAnalytics:Endpoint"]!;
        var apiKey = _config["Azure:TextAnalytics:ApiKey"];
        var logger = _loggerFactory.CreateLogger<TextAnalyticsService>();
        
        return new TextAnalyticsService(endpoint, apiKey, logger, _credential);
    }

    /// <summary>
    /// Creates Azure OpenAI embedding service.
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
    /// Creates chunking service for text processing.
    /// </summary>
    public ChunkingService CreateChunkingService()
    {
        var logger = _loggerFactory.CreateLogger<ChunkingService>();
        return new ChunkingService(logger);
    }

    /// <summary>
    /// Creates evaluation discovery service with all dependencies.
    /// </summary>
    public async Task<EvaluationDiscoveryService> CreateDiscoveryServiceAsync(HttpClient httpClient)
    {
        var storageService = await CreateStorageServiceAsync();
        var logger = _loggerFactory.CreateLogger<EvaluationDiscoveryService>();
        
        return new EvaluationDiscoveryService(_config, storageService, httpClient, _clock, logger);
    }

    /// <summary>
    /// Creates document ingestion service with all dependencies.
    /// </summary>
    public async Task<DocumentIngestionService> CreateIngestionServiceAsync()
    {
        var storageService = await CreateStorageServiceAsync();
        var docIntelligence = CreateDocumentIntelligenceService();
        var chunkingService = CreateChunkingService();
        var httpClient = new HttpClient();
        var logger = _loggerFactory.CreateLogger<DocumentIngestionService>();
        
        return new DocumentIngestionService(
            storageService,
            docIntelligence,
            chunkingService,
            httpClient,
            _clock,
            logger);
    }

    /// <summary>
    /// Creates entity extraction service with all dependencies.
    /// </summary>
    public async Task<EntityExtractionService> CreateEntityExtractionServiceAsync()
    {
        var storageService = await CreateStorageServiceAsync();
        var textAnalytics = CreateTextAnalyticsService();
        var logger = _loggerFactory.CreateLogger<EntityExtractionService>();
        
        return new EntityExtractionService(storageService, textAnalytics, _clock, logger);
    }

    /// <summary>
    /// Creates embedding generation service with all dependencies.
    /// </summary>
    public async Task<EmbeddingGenerationService> CreateEmbeddingGenerationServiceAsync()
    {
        var storageService = await CreateStorageServiceAsync();
        var embeddingService = CreateEmbeddingService();
        var logger = _loggerFactory.CreateLogger<EmbeddingGenerationService>();
        
        return new EmbeddingGenerationService(storageService, embeddingService, logger);
    }

    /// <summary>
    /// Creates evaluation sync service with all dependencies.
    /// </summary>
    public async Task<EvaluationSyncService> CreateSyncServiceAsync()
    {
        var storageService = await CreateStorageServiceAsync();
        var logger = _loggerFactory.CreateLogger<EvaluationSyncService>();

        // Embedding service is optional: when OpenAI isn't configured the sync still runs,
        // it just indexes metadata without the contentVector used for semantic discovery.
        OpenAIEmbeddingService? embeddingService = null;
        var embeddingValidation = OpenAIEmbeddingService.Validate(_config);
        if (embeddingValidation.IsValid)
            embeddingService = CreateEmbeddingService();
        else
            logger.LogWarning(
                "OpenAI embedding service not configured ({Reason}) - metadata will be synced without vectors",
                embeddingValidation.ErrorMessage);

        return new EvaluationSyncService(
            storageService,
            CreateDocumentChunkStore(),
            CreateEvaluatieMetadataStore(),
            logger,
            embeddingService);
    }
}
