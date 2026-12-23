using System.CommandLine;
using EvaluatiesConnector.Infrastructure.Azure;
using EvaluatiesConnector.Infrastructure.Azure.Services;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Infrastructure;

/// <summary>
///     CLI command for complete infrastructure reset.
///     Wipes blob storage and force-recreates the PostgreSQL search tables.
///     Thin orchestration layer around storage and database services.
/// </summary>
public static class ResetInfrastructureCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("ResetInfrastructureCommand");

        var command = new Command("reset-infrastructure",
            "Complete infrastructure reset: wipe blob storage and force-recreate the PostgreSQL search tables (EXTREMELY DESTRUCTIVE!)");

        command.SetHandler(async () =>
        {
            try
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine("╔════════════════════════════════════════════════════════════════╗");
                Console.WriteLine("║  ⚠️  COMPLETE INFRASTRUCTURE RESET - EXTREMELY DESTRUCTIVE  ⚠️  ║");
                Console.WriteLine("╚════════════════════════════════════════════════════════════════╝");
                Console.ResetColor();
                Console.WriteLine();
                Console.WriteLine("This will:");
                Console.WriteLine("  1. Delete ALL blobs from storage container");
                Console.WriteLine("  2. Delete ALL Table Storage data (state + discovery)");
                Console.WriteLine("  3. Force-drop and recreate document_chunks table");
                Console.WriteLine("  4. Force-drop and recreate evaluaties table");
                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.Write("Type 'RESET' to confirm: ");
                Console.ResetColor();
                var confirmation = Console.ReadLine();

                if (confirmation != "RESET")
                {
                    logger.LogInformation("Operation cancelled by user");
                    Environment.Exit(1);
                    return;
                }

                Console.WriteLine();
                logger.LogInformation("=== Starting complete infrastructure reset ===");
                Console.WriteLine();

                // Step 1: Clean blob storage
                logger.LogInformation("Step 1/3: Cleaning blob storage...");
                var connectionString = config["Azure:Storage:ConnectionString"];
                var accountName = config["Azure:Storage:AccountName"];
                if (string.IsNullOrWhiteSpace(connectionString) && string.IsNullOrWhiteSpace(accountName))
                    throw new InvalidOperationException("Azure Storage not configured: set Azure:Storage:ConnectionString or Azure:Storage:AccountName");
                var containerName = config["Azure:Storage:PipelineContainer"] 
                    ?? throw new InvalidOperationException("Azure Storage PipelineContainer not configured");

                var blobLogger = loggerFactory.CreateLogger<BlobStorageService>();
                var blobStorage = new BlobStorageService(connectionString, containerName, blobLogger, accountName, AzureCredentialFactory.Default);
                await blobStorage.EnsureContainerExistsAsync();
                
                // Create table service
                var metadataTableName = config["Azure:Storage:MetadataTableName"] ?? "Evaluations";
                var tableLogger = loggerFactory.CreateLogger<EvaluationMetadataTableService>();
                var tableService = new EvaluationMetadataTableService(connectionString, metadataTableName, tableLogger, accountName, AzureCredentialFactory.Default);
                
                var storageLogger = loggerFactory.CreateLogger<EvaluationStorageService>();
                var storageService = new EvaluationStorageService(blobStorage, tableService, storageLogger);
                
                var deletedCount = await storageService.DeleteAllBlobsAsync();
                Console.ForegroundColor = ConsoleColor.Green;
                logger.LogInformation("✅ Deleted {Count} blobs", deletedCount);
                Console.ResetColor();
                Console.WriteLine();

                // Step 2: Clean Table Storage
                logger.LogInformation("Step 2/4: Cleaning Table Storage...");
                var metadataCount = await tableService.DeleteAllMetadataAsync();
                Console.ForegroundColor = ConsoleColor.Green;
                logger.LogInformation("✅ Deleted {MetadataCount} metadata records",
                    metadataCount);
                Console.ResetColor();
                Console.WriteLine();

                // Step 3: Recreate document chunks table
                logger.LogInformation("Step 3/4: Force-recreating document_chunks table...");
                await using var dataSource = PostgresDataSourceFactory.Create(config);
                var schemaManager = new PostgresSchemaManager(
                    dataSource, loggerFactory.CreateLogger<PostgresSchemaManager>());

                var documentsSuccess = await schemaManager.CreateDocumentChunksTableAsync(forceRecreate: true);
                if (!documentsSuccess)
                {
                    throw new Exception("Failed to recreate document_chunks table");
                }
                Console.ForegroundColor = ConsoleColor.Green;
                logger.LogInformation("✅ document_chunks table recreated");
                Console.ResetColor();
                Console.WriteLine();

                // Step 4: Recreate evaluaties table
                logger.LogInformation("Step 4/4: Force-recreating evaluaties table...");
                var evaluatiesSuccess = await schemaManager.CreateEvaluatiesTableAsync(forceRecreate: true);
                if (!evaluatiesSuccess)
                {
                    throw new Exception("Failed to recreate evaluaties table");
                }
                Console.ForegroundColor = ConsoleColor.Green;
                logger.LogInformation("✅ evaluaties table recreated");
                Console.ResetColor();
                Console.WriteLine();

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("╔════════════════════════════════════════════════════════════╗");
                Console.WriteLine("║  🎉 Infrastructure reset complete!                        ║");
                Console.WriteLine("╚════════════════════════════════════════════════════════════╝");
                Console.ResetColor();
                Console.WriteLine();
                Console.WriteLine("Next steps:");
                Console.WriteLine("  1. Run: dotnet run -- discover --golden");
                Console.WriteLine("  2. Run: dotnet run -- ingest");
                Console.WriteLine("  3. Run: dotnet run -- extract");
                Console.WriteLine("  4. Run: dotnet run -- generate");
                Console.WriteLine("  5. Run: dotnet run -- sync");
                Console.WriteLine();
                
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Infrastructure reset failed");
                Environment.Exit(1);
            }
        });

        return command;
    }
}
