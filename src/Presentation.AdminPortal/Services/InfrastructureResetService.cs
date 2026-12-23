using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure;
using EvaluatiesConnector.Infrastructure.Azure.Services;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Infrastructure.Postgres;
using EvaluatiesConnector.Presentation.AdminPortal.Services.LogCapture;
using Microsoft.Extensions.Configuration;

namespace EvaluatiesConnector.Presentation.AdminPortal.Services;

/// <summary>
/// Service for performing complete infrastructure reset operations.
/// EXTREMELY DESTRUCTIVE - use with extreme caution!
/// </summary>
public class InfrastructureResetService
{
    private readonly IConfiguration _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly InMemoryLoggerProvider _logProvider;
    private readonly ILogger<InfrastructureResetService> _logger;

    public InfrastructureResetState State { get; private set; } = InfrastructureResetState.Idle;
    public string CurrentStep { get; private set; } = "Idle";
    public int CurrentStepNumber { get; private set; } = 0;
    public int TotalSteps { get; private set; } = 4;
    public DateTime? StartTime { get; private set; }
    public DateTime? EndTime { get; private set; }
    public TimeSpan? Duration { get; private set; }
    public string? ErrorMessage { get; private set; }

    public void UpdateDuration()
    {
        if (StartTime.HasValue)
        {
            Duration = (EndTime ?? DateTime.Now) - StartTime.Value;
        }
    }

    public InfrastructureResetService(
        IConfiguration config,
        ILoggerFactory loggerFactory,
        InMemoryLoggerProvider logProvider)
    {
        _config = config;
        _loggerFactory = loggerFactory;
        _logProvider = logProvider;
        _logger = loggerFactory.CreateLogger<InfrastructureResetService>();
    }

    public async Task ExecuteResetAsync()
    {
        if (State == InfrastructureResetState.Running)
            throw new InvalidOperationException("Reset is already running");

        _logProvider.Clear();
        ResetState();
        State = InfrastructureResetState.Running;
        StartTime = DateTime.Now;

        try
        {
            _logger.LogWarning("⚠️  COMPLETE INFRASTRUCTURE RESET - EXTREMELY DESTRUCTIVE  ⚠️");
            
            // Step 1: Clean blob storage
            CurrentStep = "Cleaning Blob Storage";
            CurrentStepNumber = 1;
            _logger.LogInformation("Step 1/4: Cleaning blob storage...");
            
            var connectionString = _config["Azure:Storage:ConnectionString"];
            var accountName = _config["Azure:Storage:AccountName"];
            var containerName = _config["Azure:Storage:PipelineContainer"]
                ?? throw new InvalidOperationException("Azure Storage PipelineContainer not configured");

            var blobLogger = _loggerFactory.CreateLogger<BlobStorageService>();
            var blobStorage = new BlobStorageService(connectionString, containerName, blobLogger, accountName, AzureCredentialFactory.Default);
            await blobStorage.EnsureContainerExistsAsync();

            var metadataTableName = _config["Azure:Storage:MetadataTableName"] ?? "Evaluations";
            var tableLogger = _loggerFactory.CreateLogger<EvaluationMetadataTableService>();
            var tableService = new EvaluationMetadataTableService(connectionString, metadataTableName, tableLogger, accountName, AzureCredentialFactory.Default);

            var storageLogger = _loggerFactory.CreateLogger<EvaluationStorageService>();
            var storageService = new EvaluationStorageService(blobStorage, tableService, storageLogger);

            var deletedCount = await storageService.DeleteAllBlobsAsync();
            _logger.LogInformation("✅ Deleted {Count} blobs", deletedCount);

            // Step 2: Clean Table Storage
            CurrentStep = "Cleaning Table Storage";
            CurrentStepNumber = 2;
            _logger.LogInformation("Step 2/4: Cleaning Table Storage...");
            
            var metadataCount = await tableService.DeleteAllMetadataAsync();
            _logger.LogInformation("✅ Deleted {MetadataCount} metadata records",
                metadataCount);

            // Step 3: Recreate document chunks table
            CurrentStep = "Recreating Document Chunks Table";
            CurrentStepNumber = 3;
            _logger.LogInformation("Step 3/4: Force-recreating document_chunks table...");

            await using var dataSource = PostgresDataSourceFactory.Create(_config);
            var schemaManager = new PostgresSchemaManager(
                dataSource, _loggerFactory.CreateLogger<PostgresSchemaManager>());

            var documentsSuccess = await schemaManager.CreateDocumentChunksTableAsync(forceRecreate: true);
            if (!documentsSuccess)
            {
                throw new Exception("Failed to recreate document_chunks table");
            }
            _logger.LogInformation("✅ document_chunks table recreated");

            // Step 4: Recreate evaluaties table
            CurrentStep = "Recreating Evaluaties Table";
            CurrentStepNumber = 4;
            _logger.LogInformation("Step 4/4: Force-recreating evaluaties table...");

            var evaluatiesSuccess = await schemaManager.CreateEvaluatiesTableAsync(forceRecreate: true);
            if (!evaluatiesSuccess)
            {
                throw new Exception("Failed to recreate evaluaties table");
            }
            _logger.LogInformation("✅ evaluaties table recreated");

            State = InfrastructureResetState.Completed;
            EndTime = DateTime.Now;
            CurrentStep = "Completed";
            _logger.LogInformation("🎉 Infrastructure reset complete!");
            _logger.LogInformation("Next steps: Run discovery, ingest, extract, generate, and sync");
        }
        catch (Exception ex)
        {
            State = InfrastructureResetState.Failed;
            EndTime = DateTime.Now;
            ErrorMessage = ex.Message;
            _logger.LogError(ex, "Infrastructure reset failed");
        }
    }

    private void ResetState()
    {
        CurrentStep = "Idle";
        CurrentStepNumber = 0;
        StartTime = null;
        EndTime = null;
        Duration = null;
        ErrorMessage = null;
    }
}

public enum InfrastructureResetState
{
    Idle,
    Running,
    Completed,
    Failed
}
