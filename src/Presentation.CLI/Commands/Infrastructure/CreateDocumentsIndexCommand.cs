using System.CommandLine;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Infrastructure;

public static class CreateDocumentsIndexCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("CreateDocumentsIndexCommand");

        var forceRecreateOption = new Option<bool>(
            "--force-recreate",
            description: "Force delete and recreate the index (will fail if referenced by Knowledge Sources)",
            getDefaultValue: () => false);

        var command = new Command("create-documents-index",
            "Create or update Azure AI Search index for document chunks");
        command.AddOption(forceRecreateOption);

        command.SetHandler(async forceRecreate =>
        {
            try
            {
                var serviceLogger = loggerFactory.CreateLogger<IndexManagementService>();
                var service = new IndexManagementService(config, serviceLogger, loggerFactory);
                
                var success = await service.CreateDocumentsIndexAsync(forceRecreate);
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