using System.CommandLine;
using EvaluatiesConnector.Interface.CLI.Commands.Pipeline;
using EvaluatiesConnector.Interface.CLI.Commands.Infrastructure;
using EvaluatiesConnector.Interface.CLI.Commands.Search;
using EvaluatiesConnector.Infrastructure.Azure.AI;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Application.Ingestion.src.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

// Build configuration
var config = new ConfigurationBuilder()
    .AddJsonFile("appsettings.json", false)
    .AddEnvironmentVariables()
    .Build();

// Set up logging
using var loggerFactory = LoggerFactory.Create(builder =>
{
    builder
        .AddConsole()
        .SetMinimumLevel(LogLevel.Information);
});

// Create root command
var rootCommand = new RootCommand("BeleidsEvaluaties Semantic Search - Simple document indexing and search");

// Pipeline Commands (Data Ingestion)
rootCommand.AddCommand(DiscoverEvaluatiesCommand.Create(config, loggerFactory));
rootCommand.AddCommand(IngestDocumentsCommand.Create(config, loggerFactory));
rootCommand.AddCommand(ExtractEntitiesCommand.Create(config, loggerFactory));
rootCommand.AddCommand(GenerateEmbeddingsCommand.Create(config, loggerFactory));
rootCommand.AddCommand(SyncCommand.Create(config, loggerFactory));

// Infrastructure Commands (Table & Setup Management)
rootCommand.AddCommand(CreateDocumentsIndexCommand.Create(config, loggerFactory));
rootCommand.AddCommand(CreateEvaluatiesIndexCommand.Create(config, loggerFactory));
rootCommand.AddCommand(CleanBlobStorageCommand.Create(config, loggerFactory));
rootCommand.AddCommand(ResetInfrastructureCommand.Create(config, loggerFactory));
rootCommand.AddCommand(MigrateFromAzureSearchCommand.Create(config, loggerFactory));

// Search Commands (Query & Discovery)
rootCommand.AddCommand(SearchEvaluatiesCommand.Create(config, loggerFactory));
rootCommand.AddCommand(FindEvaluatiesCommand.Create(config, loggerFactory));

// Execute
return await rootCommand.InvokeAsync(args);