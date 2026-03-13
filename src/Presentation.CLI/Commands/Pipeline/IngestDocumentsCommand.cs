using System.CommandLine;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Application.Ingestion.src.Stages.ArtifactProcessing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Pipeline;

public static class IngestDocumentsCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("IngestDocumentsCommand");
        var factory = new PipelineServiceFactory(config, loggerFactory, new SystemClock());

        var command = new Command("ingest", "Ingest documents (PDFs) and extract text chunks for indexing");
        
        var parallelismOption = PipelineOptions.CreateParallelismOption();
        var forceOption = PipelineOptions.CreateForceOption();
        var pdfBatchSizeOption = PipelineOptions.CreatePdfBatchSizeOption();
        
        command.AddOption(parallelismOption);
        command.AddOption(forceOption);
        command.AddOption(pdfBatchSizeOption);

        command.SetHandler(async (parallelism, force, pdfBatchSize) =>
        {
            try
            {
                logger.LogInformation("Starting document ingestion...");

                parallelism = PipelineOptions.ValidateParallelism(parallelism);
                var ingester = await factory.CreateIngestionServiceAsync();

                var options = new IngestionOptions
                {
                    MaxDegreeOfParallelism = parallelism,
                    ForceReprocess = force,
                    PdfBatchSize = pdfBatchSize
                };

                await ingester.IngestAsync(options);

                logger.LogInformation("Document ingestion complete");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during document ingestion");
                Environment.Exit(1);
            }
        }, parallelismOption, forceOption, pdfBatchSizeOption);

        return command;
    }
}