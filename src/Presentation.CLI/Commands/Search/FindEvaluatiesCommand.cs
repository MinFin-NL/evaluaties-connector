using System.CommandLine;
using Azure.AI.OpenAI;
using EvaluatiesConnector.Domain.Domain;
using EvaluatiesConnector.Application.Query.Common.Factories;
using EvaluatiesConnector.Application.Query.DiscoverEvaluaties;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Search;

/// <summary>
///     CLI command for finding/discovering policy evaluations by metadata.
///     Uses semantic search on metadata (title, departments, chapter) to find relevant evaluations.
/// </summary>
public static class FindEvaluatiesCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("FindEvaluatiesCommand");
        var factory = new SearchServiceFactory(config, loggerFactory);

        var queryOption = new Option<string?>("--query", "Search query for semantic discovery (e.g., 'defense personnel', 'climate policy')");
        var yearsOption = new Option<string?>("--years", "Years to filter: '2023' (exact), '2020-2023' (range), '2020,2022,2024' (list), '>2030', '>=2031', '<2020', '<=2019' (comparison)");
        var typesOption = new Option<string[]?>("--types", "Research types to filter") { AllowMultipleArgumentsPerToken = true };
        var statusesOption = new Option<string[]?>("--statuses", "Statuses to filter") { AllowMultipleArgumentsPerToken = true };
        var ministryOption = new Option<string?>("--ministry", "Ministry to filter: Financien, Onderwijs, Justitie, Defensie, BuitenlandseZaken, Infrastructuur, BinnenlandseZaken, Economie, SocialeZaken, Volksgezondheid, Landbouw, Klimaat, Asiel, Wonen, Groeifonds, etc.");

        var command = new Command("find-evaluaties", "Find policy evaluations using semantic search on metadata");
        command.AddOption(queryOption);
        command.AddOption(yearsOption);
        command.AddOption(typesOption);
        command.AddOption(statusesOption);
        command.AddOption(ministryOption);

        command.SetHandler(async (query, years, types, statuses, ministry) =>
        {
            try
            {
                logger.LogInformation("🔍 Finding policy evaluations");
                if (!string.IsNullOrWhiteSpace(query))
                    logger.LogInformation("Query: '{Query}'", query);
                if (!string.IsNullOrWhiteSpace(years))
                    logger.LogInformation("Years: {Years}", years);
                if (types?.Length > 0)
                    logger.LogInformation("Types: {Types}", string.Join(", ", types));
                if (statuses?.Length > 0)
                    logger.LogInformation("Statuses: {Statuses}", string.Join(", ", statuses));
                if (!string.IsNullOrWhiteSpace(ministry))
                    logger.LogInformation("Ministry: {Ministry}", ministry);

                var executor = factory.CreateDiscoverExecutor();

                var options = new DiscoverEvaluatiesOptions
                {
                    Query = query,
                    Years = years,
                    Types = types?.Select(t => ParseDocumentType(t)).ToArray(),
                    Statuses = statuses?.Select(s => ParseDocumentStatus(s)).ToArray(),
                    Ministry = string.IsNullOrWhiteSpace(ministry) ? null : ParseMinistry(ministry)
                };

                var result = await executor.DiscoverAsync(options);

                if (!string.IsNullOrEmpty(result.ErrorMessage))
                {
                    logger.LogError("❌ Error: {ErrorMessage}", result.ErrorMessage);
                    return;
                }

                if (result.TotalCount == 0)
                {
                    logger.LogWarning("❌ No evaluations found");
                    return;
                }

                logger.LogInformation("✅ Found {TotalCount} evaluations", result.TotalCount);
                logger.LogInformation("");
                logger.LogInformation("==============================================");
                logger.LogInformation("Results:");
                logger.LogInformation("==============================================");

                for (var i = 0; i < result.Evaluaties.Count; i++)
                {
                    var eval = result.Evaluaties[i];
                    logger.LogInformation("");
                    logger.LogInformation("--- Result {ResultNumber} ---", i + 1);
                    logger.LogInformation("ID: {Id}", eval.Id);
                    logger.LogInformation("Title: {Title}", eval.Title);
                    if (!string.IsNullOrEmpty(eval.ResearchType))
                        logger.LogInformation("Type: {Type}", eval.ResearchType);
                    if (eval.CompletionYear.HasValue)
                        logger.LogInformation("Year: {Year}", eval.CompletionYear);
                    if (!string.IsNullOrEmpty(eval.Departments))
                        logger.LogInformation("Departments: {Departments}", eval.Departments);
                    if (!string.IsNullOrEmpty(eval.Chapter))
                        logger.LogInformation("Chapter: {Chapter}", eval.Chapter);
                    if (!string.IsNullOrEmpty(eval.Status))
                        logger.LogInformation("Status: {Status}", eval.Status);
                    logger.LogInformation("URL: {Url}", eval.SourceUrl);
                    if (eval.ParsedDocumentUrls.Count > 0)
                    {
                        logger.LogInformation("Parsed Documents:");
                        foreach (var url in eval.ParsedDocumentUrls)
                        {
                            logger.LogInformation("  - {Url}", url);
                        }
                    }
                }

                logger.LogInformation("");
                logger.LogInformation("==============================================");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error during evaluation discovery");
            }
        }, queryOption, yearsOption, typesOption, statusesOption, ministryOption);

        return command;
    }

    private static DocumentType ParseDocumentType(string type)
    {
        return type.ToLowerInvariant() switch
        {
            "ibo" => DocumentType.IBO,
            "beleidsdoorlichting" => DocumentType.Beleidsdoorlichting,
            "heroverweging" => DocumentType.Heroverweging,
            "agentschapsdoorlichting" => DocumentType.Agentschapsdoorlichting,
            _ => throw new ArgumentException($"Unknown document type: {type}")
        };
    }

    private static DocumentStatus ParseDocumentStatus(string status)
    {
        return status.ToLowerInvariant() switch
        {
            "afgerond" => DocumentStatus.Afgerond,
            "aangekondigd" => DocumentStatus.Aangekondigd,
            "inuitvoering" => DocumentStatus.InUitvoering,
            "geannuleerd" => DocumentStatus.Geannuleerd,
            _ => throw new ArgumentException($"Unknown status: {status}")
        };
    }

    private static Ministry ParseMinistry(string ministry)
    {
        return ministry.ToLowerInvariant() switch
        {
            "algemenezaken" => Ministry.AlgemeneZaken,
            "koninkrijksrelaties" => Ministry.Koninkrijksrelaties,
            "buitenlandsezaken" => Ministry.BuitenlandseZaken,
            "justitie" => Ministry.Justitie,
            "binnenlandsezaken" => Ministry.BinnenlandseZaken,
            "onderwijs" => Ministry.Onderwijs,
            "financien" => Ministry.Financien,
            "defensie" => Ministry.Defensie,
            "volkshuisvestingoudro" => Ministry.VolkshuisvestingOudRO,
            "infrastructuur" => Ministry.Infrastructuur,
            "economie" => Ministry.Economie,
            "landbouw" => Ministry.Landbouw,
            "socialezaken" => Ministry.SocialeZaken,
            "volksgezondheid" => Ministry.Volksgezondheid,
            "buitenlandsehandel" => Ministry.BuitenlandseHandel,
            "wonen" => Ministry.Wonen,
            "asiel" => Ministry.Asiel,
            "volkshuisvestingnieuwro" => Ministry.VolkshuisvestingNieuwRO,
            "klimaat" => Ministry.Klimaat,
            "groeifonds" => Ministry.Groeifonds,
            _ => throw new ArgumentException($"Unknown ministry: {ministry}. Valid values: Financien, Onderwijs, Justitie, Defensie, BuitenlandseZaken, Infrastructuur, BinnenlandseZaken, Economie, SocialeZaken, Volksgezondheid, Landbouw, Klimaat, Asiel, Wonen, Groeifonds, AlgemeneZaken, Koninkrijksrelaties, VolkshuisvestingOudRO, BuitenlandseHandel, VolkshuisvestingNieuwRO")
        };
    }
}
