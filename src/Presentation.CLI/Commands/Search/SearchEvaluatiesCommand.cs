using System.CommandLine;
using EvaluatiesConnector.Domain.Domain;
using EvaluatiesConnector.Application.Query.Common.Factories;
using EvaluatiesConnector.Application.Query.SearchDocuments;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Interface.CLI.Commands.Search;

/// <summary>
///     CLI command for searching policy evaluations using hybrid search approach.
///     Supports both entity-based filtering and semantic search.
/// </summary>
public static class SearchEvaluatiesCommand
{
    public static Command Create(IConfiguration config, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("SearchEvaluatiesCommand");
        var factory = new SearchServiceFactory(config, loggerFactory);

        var queryOption = new Option<string>("--query", "Search query in Dutch") { IsRequired = true };
        var topKOption = new Option<int>("--top-k", () => 10, "Maximum number of results (1-20)");
        var evaluationIdsOption = new Option<string[]?>("--evaluation-ids", "Evaluation IDs to filter by (comma-separated)") { AllowMultipleArgumentsPerToken = true };
        var organizationsOption = new Option<string[]?>("--organizations", "Organization names to filter by (comma-separated)") { AllowMultipleArgumentsPerToken = true };
        var yearsOption = new Option<string?>("--years", "Years to filter: '2023' (exact), '2020-2023' (range), '2020,2022,2024' (list), '>2030', '>=2031', '<2020', '<=2019' (comparison)");
        var ministryOption = new Option<string?>("--ministry", "Ministry to filter: Financien, Onderwijs, Justitie, Defensie, BuitenlandseZaken, Infrastructuur, BinnenlandseZaken, Economie, SocialeZaken, Volksgezondheid, Landbouw, Klimaat, Asiel, Wonen, Groeifonds, etc.");

        var command = new Command("search-evaluaties", "Search policy evaluation content using hybrid search");
        command.AddOption(queryOption);
        command.AddOption(topKOption);
        command.AddOption(evaluationIdsOption);
        command.AddOption(organizationsOption);
        command.AddOption(yearsOption);
        command.AddOption(ministryOption);

        command.SetHandler(async (query, topK, evaluationIds, organizations, years, ministry) =>
        {
            try
            {
                logger.LogInformation("🔍 Searching policy evaluations");
                logger.LogInformation("Query: '{Query}'", query);
                logger.LogInformation("Max results: {TopK}", topK);
                
                if (evaluationIds?.Length > 0)
                    logger.LogInformation("Evaluation IDs filter: {EvaluationIds}", string.Join(", ", evaluationIds));
                
                if (organizations?.Length > 0)
                    logger.LogInformation("Organizations filter: {Organizations}", string.Join(", ", organizations));
                
                if (!string.IsNullOrWhiteSpace(years))
                    logger.LogInformation("Years filter: {Years}", years);
                
                if (!string.IsNullOrWhiteSpace(ministry))
                    logger.LogInformation("Ministry filter: {Ministry}", ministry);

                var executor = factory.CreateSearchExecutor();

                var searchOptions = new SearchDocumentsOptions
                {
                    EvaluationFilter = evaluationIds?.Length > 0 ? string.Join(",", evaluationIds) : null,
                    Organizations = organizations,
                    Years = years,
                    Ministry = string.IsNullOrWhiteSpace(ministry) ? null : ParseMinistry(ministry)
                };

                var result = await executor.SearchAsync(query, topK, searchOptions);

                if (result.TotalResults == 0)
                {
                    logger.LogWarning("❌ No results found for query: '{Query}'", query);
                    return;
                }

                logger.LogInformation("✅ Found {TotalResults} results", result.TotalResults);
                
                if (!string.IsNullOrEmpty(result.Message))
                {
                    logger.LogInformation("📝 {Message}", result.Message);
                }

                logger.LogInformation("");
                logger.LogInformation("==============================================");
                logger.LogInformation("Results:");
                logger.LogInformation("==============================================");

                for (var i = 0; i < result.Results.Count; i++)
                {
                    var doc = result.Results[i];
                    logger.LogInformation("");
                    logger.LogInformation("--- Result {ResultNumber} ---", i + 1);
                    logger.LogInformation("Policy: {EvaluationTitle}", doc.EvaluationTitle);
                    logger.LogInformation("Artifact: {ArtifactName}", doc.ArtifactName);
                    if (!string.IsNullOrEmpty(doc.Chapter))
                        logger.LogInformation("Chapter: {Chapter}", doc.Chapter);
                    if (!string.IsNullOrEmpty(doc.Heading))
                        logger.LogInformation("Heading: {Heading}", doc.Heading);
                    logger.LogInformation("Page(s): {PageRange}", doc.PageRange);
                    
                    if (doc.Organizations.Any())
                        logger.LogInformation("Organizations: {Organizations}", string.Join(", ", doc.Organizations));
                    
                    if (doc.Persons.Any())
                        logger.LogInformation("Persons: {Persons}", string.Join(", ", doc.Persons));
                    
                    if (doc.Locations.Any())
                        logger.LogInformation("Locations: {Locations}", string.Join(", ", doc.Locations));

                    logger.LogInformation("Relevance Score: {Score:F3}", doc.RerankerScore ?? doc.Score);
                    
                    // Show content preview (first 300 chars)
                    var preview = doc.Content.Length > 300 
                        ? doc.Content[..300] + "..." 
                        : doc.Content;
                    logger.LogInformation("Content: {Preview}", preview);
                    logger.LogInformation("");
                }

                logger.LogInformation("==============================================");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "❌ Error during search");
                Environment.Exit(1);
            }
        }, queryOption, topKOption, evaluationIdsOption, organizationsOption, yearsOption, ministryOption);

        return command;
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
