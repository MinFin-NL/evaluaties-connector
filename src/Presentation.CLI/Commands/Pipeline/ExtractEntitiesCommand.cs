using System.CommandLine;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EntityExtraction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Pipeline;

public static class ExtractEntitiesCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("ExtractEntitiesCommand");
        var factory = new PipelineServiceFactory(config, loggerFactory, new SystemClock());

        var command = new Command("extract",
            "Extract entities and key phrases from chunks using Azure Text Analytics");
        command.AddOption(PipelineOptions.CreateParallelismOption());
        command.AddOption(PipelineOptions.CreateForceOption());

        command.SetHandler(async (parallelism, force) =>
        {
            try
            {
                logger.LogInformation("Starting entity extraction process...");

                parallelism = PipelineOptions.ValidateParallelism(parallelism);
                var extractor = await factory.CreateEntityExtractionServiceAsync();

                var options = new EntityExtractionOptions
                {
                    BasePath = config["Storage:LocalPath"] ?? "../.output",
                    MaxParallelPolicies = parallelism,
                    ForceReprocess = force
                };

                await extractor.ExtractAsync(options);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during entity extraction");
                Environment.Exit(1);
            }
        }, PipelineOptions.CreateParallelismOption(), PipelineOptions.CreateForceOption());

        return command;
    }
}