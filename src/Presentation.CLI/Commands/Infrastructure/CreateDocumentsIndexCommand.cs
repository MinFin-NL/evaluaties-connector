using System.CommandLine;
using EvaluatiesConnector.Infrastructure.Postgres;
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
            description: "Force drop and recreate the document_chunks table (deletes all indexed chunks!)",
            getDefaultValue: () => false);

        var command = new Command("create-documents-index",
            "Create or update the PostgreSQL document_chunks table for document chunks");
        command.AddOption(forceRecreateOption);

        command.SetHandler(async forceRecreate =>
        {
            try
            {
                await using var dataSource = PostgresDataSourceFactory.Create(config);
                var schemaManager = new PostgresSchemaManager(
                    dataSource, loggerFactory.CreateLogger<PostgresSchemaManager>());

                var success = await schemaManager.CreateDocumentChunksTableAsync(forceRecreate);
                Environment.Exit(success ? 0 : 1);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error creating table");
                Environment.Exit(1);
            }
        }, forceRecreateOption);

        return command;
    }
}
