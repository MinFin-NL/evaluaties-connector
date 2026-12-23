using System.CommandLine;
using EvaluatiesConnector.Infrastructure.Azure;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Services;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Infrastructure;

/// <summary>
///     CLI command for cleaning all blobs from the storage container.
///     Thin wrapper around EvaluationStorageService cleanup functionality.
/// </summary>
public static class CleanBlobStorageCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("CleanBlobStorageCommand");

        var command = new Command("clean-blob-storage",
            "Delete all blobs from the storage container (DESTRUCTIVE operation!)");

        command.SetHandler(async () =>
        {
            try
            {
                var connectionString = config["Azure:Storage:ConnectionString"];
                var accountName = config["Azure:Storage:AccountName"];
                if (string.IsNullOrWhiteSpace(connectionString) && string.IsNullOrWhiteSpace(accountName))
                    throw new InvalidOperationException("Azure Storage not configured: set Azure:Storage:ConnectionString or Azure:Storage:AccountName");
                var containerName = config["Azure:Storage:PipelineContainer"] 
                    ?? throw new InvalidOperationException("Azure Storage PipelineContainer not configured");

                logger.LogWarning("⚠️  WARNING: This will DELETE ALL blobs from container '{Container}'", containerName);
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.Write("Type 'DELETE' to confirm: ");
                Console.ResetColor();
                var confirmation = Console.ReadLine();

                if (confirmation != "DELETE")
                {
                    logger.LogInformation("Operation cancelled by user");
                    Environment.Exit(1);
                    return;
                }

                var blobLogger = loggerFactory.CreateLogger<BlobStorageService>();
                var blobStorage = new BlobStorageService(connectionString, containerName, blobLogger, accountName, AzureCredentialFactory.Default);
                await blobStorage.EnsureContainerExistsAsync();
                
                // Table service for metadata storage
                var tableConnectionString = config.GetConnectionString("AzureWebJobsStorage");
                var metadataTableName = config["Azure:Storage:MetadataTableName"] ?? "Evaluations";
                var tableLogger = loggerFactory.CreateLogger<EvaluationMetadataTableService>();
                var tableService = new EvaluationMetadataTableService(tableConnectionString, metadataTableName, tableLogger, accountName, AzureCredentialFactory.Default);
                
                var serviceLogger = loggerFactory.CreateLogger<EvaluationStorageService>();
                var storageService = new EvaluationStorageService(blobStorage, tableService, serviceLogger);

                logger.LogInformation("Starting blob deletion from container '{Container}'...", containerName);
                var deletedCount = await storageService.DeleteAllBlobsAsync();

                Console.ForegroundColor = ConsoleColor.Green;
                logger.LogInformation("✅ Successfully deleted {Count} blobs from '{Container}'", deletedCount, containerName);
                Console.ResetColor();
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to clean blob storage");
                Environment.Exit(1);
            }
        });

        return command;
    }
}
