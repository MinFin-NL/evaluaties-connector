using System.CommandLine;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Infrastructure;

public static class CreateEvaluatiesIndexCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("CreateEvaluatiesIndexCommand");

        var forceRecreateOption = new Option<bool>(
            "--force-recreate",
            description: "Force delete and recreate the index (will delete Knowledge Bases and Sources if needed)",
            getDefaultValue: () => false);

        var command = new Command("create-evaluaties-index",
            "Create or update Azure AI Search index for evaluaties metadata");
        command.AddOption(forceRecreateOption);

        command.SetHandler(async forceRecreate =>
        {
            try
            {
                var serviceLogger = loggerFactory.CreateLogger<IndexManagementService>();
                var service = new IndexManagementService(config, serviceLogger, loggerFactory);
                
                var success = await service.CreateEvaluatiesIndexAsync(forceRecreate);
                Environment.Exit(success ? 0 : 1);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error creating index");
                Environment.Exit(1);
            }
        }, forceRecreateOption);

        return command;
    }
}