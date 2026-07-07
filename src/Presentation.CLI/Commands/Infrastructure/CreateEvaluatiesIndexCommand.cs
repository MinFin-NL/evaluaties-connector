using System.CommandLine;
using EvaluatiesConnector.Infrastructure.Postgres;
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
            description: "Force drop and recreate the evaluaties table (deletes all indexed metadata!)",
            getDefaultValue: () => false);

        var command = new Command("create-evaluaties-index",
            "Create or update the PostgreSQL evaluaties table for evaluaties metadata");
        command.AddOption(forceRecreateOption);

        command.SetHandler(async forceRecreate =>
        {
            try
            {
                await using var dataSource = PostgresDataSourceFactory.Create(config);
                var schemaManager = new PostgresSchemaManager(
                    dataSource, loggerFactory.CreateLogger<PostgresSchemaManager>());

                var success = await schemaManager.CreateEvaluatiesTableAsync(forceRecreate);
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
