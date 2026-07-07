using System.CommandLine;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Application.Ingestion.src.Stages.IndexSynchronization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Pipeline;

/// <summary>
///     Thin wrapper command for syncing evaluations to Azure AI Search.
///     Handles additions, updates, and deletions (hard delete).
/// </summary>
public static class SyncCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("SyncCommand");
        var factory = new PipelineServiceFactory(config, loggerFactory, new SystemClock());

        var command = new Command("sync",
            "Sync evaluations to the PostgreSQL search tables (add, update, delete)");

        var forceFull = new Option<bool>(
            "--force-full",
            description: "Force re-sync all evaluations, ignoring IndexedAt timestamp",
            getDefaultValue: () => false);

        command.AddOption(forceFull);

        command.SetHandler(async (bool forceFullValue) =>
        {
            try
            {
                var syncer = await factory.CreateSyncServiceAsync();

                var result = await syncer.SyncAsync(new SyncOptions
                {
                    ForceFull = forceFullValue
                });

                if (result.AddedCount == 0 && result.UpdatedCount == 0 && result.DeletedCount == 0)
                {
                    logger.LogInformation("No changes to sync");
                    return;
                }

                logger.LogInformation("Sync complete: +{Added} ~{Updated} -{Deleted}",
                    result.AddedCount, result.UpdatedCount, result.DeletedCount);

                if (result.FailedCount > 0)
                {
                    logger.LogWarning("Some evaluations failed: {Failed}",
                        string.Join(", ", result.FailedEvaluationIds));
                    Environment.Exit(1);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during sync");
                Environment.Exit(1);
            }
        }, forceFull);

        return command;
    }
}
