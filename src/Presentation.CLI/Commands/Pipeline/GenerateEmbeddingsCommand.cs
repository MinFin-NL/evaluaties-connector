using System.CommandLine;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EmbeddingGeneration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Pipeline;

public static class GenerateEmbeddingsCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("GenerateEmbeddingsCommand");
        var factory = new PipelineServiceFactory(config, loggerFactory, new SystemClock());

        var command = new Command("generate", "Generate vector embeddings for chunks using Azure OpenAI");
        command.AddOption(PipelineOptions.CreateParallelismOption());
        command.AddOption(PipelineOptions.CreateForceOption());

        command.SetHandler(async (parallelism, force) =>
        {
            try
            {
                logger.LogInformation("Starting embedding generation process...");

                parallelism = PipelineOptions.ValidateParallelism(parallelism);
                var generator = await factory.CreateEmbeddingGenerationServiceAsync();

                var options = new EmbeddingGenerationOptions
                {
                    BasePath = config["Storage:LocalPath"] ?? "../.output",
                    MaxParallelPolicies = parallelism,
                    ForceReprocess = force
                };

                await generator.GenerateAsync(options);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during embedding generation");
                Environment.Exit(1);
            }
        }, PipelineOptions.CreateParallelismOption(), PipelineOptions.CreateForceOption());

        return command;
    }
}