using System.CommandLine;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Application.Ingestion.src.Stages.EvaluationDiscovery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Pipeline;

public static class DiscoverEvaluatiesCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("DiscoverEvaluaties");
        var factory = new PipelineServiceFactory(config, loggerFactory, new SystemClock());

        var goldenOption = new Option<bool>(
            "--golden",
            description: "Use predefined golden URLs for testing instead of discovering all evaluaties",
            getDefaultValue: () => false);

        var singleUrlOption = new Option<string?>(
            "--url",
            "Discover a single specific URL (for debugging)");

        var parallelismOption = new Option<int>(
            "--parallelism",
            description: "Number of concurrent discovery operations (0 or 1 = sequential, 2-5 = parallel, default: 3)",
            getDefaultValue: () => 3);

        var skipUnchangedOption = new Option<bool>(
            "--skip-unchanged",
            description: "Skip crawling unchanged documents (compare ContentHash, default: true)",
            getDefaultValue: () => true);

        var forceFull = new Option<bool>(
            "--force-full",
            description: "Force full crawl, ignoring change detection (re-crawl everything)",
            getDefaultValue: () => false);

        var debugOption = new Option<bool>(
            "--debug",
            description: "Enable debug mode - saves discovered URLs to timestamped file in blob storage",
            getDefaultValue: () => false);

        var metadataOnlyOption = new Option<bool>(
            "--metadata-only",
            description: "Update only metadata (title, chapter, year, etc.) without re-processing PDFs. Clears IndexedAt so sync picks up the changes.",
            getDefaultValue: () => false);

        var command = new Command("discover",
            "Discover policy evaluations (beleidsevaluaties) from rijksfinancien.nl");
        command.AddOption(goldenOption);
        command.AddOption(singleUrlOption);
        command.AddOption(parallelismOption);
        command.AddOption(skipUnchangedOption);
        command.AddOption(forceFull);
        command.AddOption(debugOption);
        command.AddOption(metadataOnlyOption);

        command.SetHandler(async (useGolden, singleUrl, parallelism, skipUnchanged, forceFull, debug, metadataOnly) =>
        {
            try
            {
                // Validate flags
                if (forceFull && skipUnchanged)
                {
                    logger.LogWarning("--force-full overrides --skip-unchanged, disabling change detection");
                    skipUnchanged = false;
                }

                if (metadataOnly && forceFull)
                    logger.LogWarning("--metadata-only with --force-full: metadata will be updated for all evaluations");

                var storageService = await factory.CreateStorageServiceAsync();
                var discovererLogger = loggerFactory.CreateLogger<EvaluationDiscoveryService>();
                var httpClient = new HttpClient();
                var discoverer = new EvaluationDiscoveryService(config, storageService, httpClient, new SystemClock(), discovererLogger);

                var options = new DiscoveryOptions
                {
                    UseGoldenUrls = useGolden,
                    SingleUrl = singleUrl,
                    MaxDegreeOfParallelism = parallelism,
                    SkipUnchanged = skipUnchanged && !forceFull,
                    DebugMode = debug,
                    MetadataOnly = metadataOnly
                };

                var result = await discoverer.DiscoverAsync(options);

                // Exit with error code if any failures occurred
                if (result.FailedUrls.Any())
                {
                    logger.LogError("Discovery completed with {FailedCount} failures", result.FailedUrls.Count);
                    Environment.Exit(1);
                }
                else
                {
                    logger.LogInformation("Discovery completed successfully!");
                    logger.LogInformation("Successfully discovered {SuccessCount} evaluaties",
                        result.SuccessfulDocuments.Count);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Fatal error during discovery");
                Environment.Exit(1);
            }
        }, goldenOption, singleUrlOption, parallelismOption, skipUnchangedOption, forceFull, debugOption, metadataOnlyOption);

        return command;
    }
}