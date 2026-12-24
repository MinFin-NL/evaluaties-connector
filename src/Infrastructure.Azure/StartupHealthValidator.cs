using Azure;
using Azure.AI.DocumentIntelligence;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Search.Documents.Indexes;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.Services;

/// <summary>
/// Validates Azure service connectivity at application startup.
/// Performs one-time API calls to ensure services are accessible before accepting requests.
/// Supports key-optional authentication: uses API key if configured, otherwise TokenCredential (managed identity).
/// </summary>
public class StartupHealthValidator
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<StartupHealthValidator> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TokenCredential _credential;

    public StartupHealthValidator(IConfiguration configuration, ILogger<StartupHealthValidator> logger, ILoggerFactory loggerFactory, TokenCredential? credential = null)
    {
        _configuration = configuration;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _credential = credential ?? AzureCredentialFactory.Default;
    }

    public enum AzureService
    {
        DocumentIntelligence,
        Search,
        OpenAI
    }

    /// <summary>
    /// Validates specified Azure services. Throws exception if any service fails.
    /// </summary>
    public async Task ValidateServicesAsync(
        AzureService[] services, 
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Starting Azure services validation...");

        var validationTasks = services.Select(service => service switch
        {
            AzureService.DocumentIntelligence => ValidateDocumentIntelligenceAsync(cancellationToken),
            AzureService.Search => ValidateAzureSearchAsync(cancellationToken),
            AzureService.OpenAI => ValidateAzureOpenAIAsync(cancellationToken),
            _ => throw new ArgumentException($"Unknown service: {service}")
        }).ToList();

        try
        {
            await Task.WhenAll(validationTasks);
            _logger.LogInformation("✓ All Azure services validated successfully");
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Azure service validation failed. Application cannot start.");
            throw;
        }
    }

    private async Task ValidateDocumentIntelligenceAsync(CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = _configuration["Azure:DocumentIntelligence:Endpoint"] 
                ?? throw new InvalidOperationException("DocumentIntelligence endpoint not configured");
            var apiKey = _configuration["Azure:DocumentIntelligence:ApiKey"];

            DocumentIntelligenceClient client;
            if (!string.IsNullOrWhiteSpace(apiKey))
                client = new DocumentIntelligenceClient(new Uri(endpoint), new AzureKeyCredential(apiKey));
            else
                client = new DocumentIntelligenceClient(new Uri(endpoint), _credential);

            // Minimal validation: analyze a tiny PDF to verify service is accessible
            var minimalPdf = Convert.FromBase64String(
                "JVBERi0xLjAKMSAwIG9iago8PC9UeXBlL0NhdGFsb2cvUGFnZXMgMiAwIFI+PmVuZG9iag" +
                "oyIDAgb2JqCjw8L1R5cGUvUGFnZXMvS2lkc1szIDAgUl0vQ291bnQgMT4+ZW5kb2JqCjMg" +
                "MCBvYmoKPDwvVHlwZS9QYWdlL01lZGlhQm94WzAgMCA2MTIgNzkyXT4+ZW5kb2JqCnhyZWY" +
                "KMCAyCnRyYWlsZXIKPDwvU2l6ZSAyL1Jvb3QgMSAwIFI+PgpzdGFydHhyZWYKCiUlRU9G");

            var content = new AnalyzeDocumentContent
            {
                Base64Source = BinaryData.FromBytes(minimalPdf)
            };

            await client.AnalyzeDocumentAsync(
                WaitUntil.Started,
                "prebuilt-layout",
                content,
                cancellationToken: cancellationToken);

            _logger.LogInformation("✓ Azure Document Intelligence: Connected");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "✗ Azure Document Intelligence: Failed");
            throw new InvalidOperationException("Azure Document Intelligence is not accessible", ex);
        }
    }

    private async Task ValidateAzureSearchAsync(CancellationToken cancellationToken)
    {
        try
        {
            _ = _configuration["Azure:Search:Endpoint"]
                ?? throw new InvalidOperationException("Search endpoint not configured");
            var documentsIndexName = _configuration["Azure:Search:DocumentsIndexName"] 
                ?? throw new InvalidOperationException("Documents index name not configured");
            var evaluatiesIndexName = _configuration["Azure:Search:EvaluatiesIndexName"] 
                ?? throw new InvalidOperationException("Evaluaties index name not configured");

            // Count documents instead of reading the index definition: the MCP server's identity
            // only has Search Index Data Reader, which doesn't cover definitions.
            var documentsClient = SearchIndexService.CreateSearchClient(_configuration, documentsIndexName, _credential);
            var evaluatiesClient = SearchIndexService.CreateSearchClient(_configuration, evaluatiesIndexName, _credential);

            var indexManagement = new IndexManagementService(_configuration, 
                _loggerFactory.CreateLogger<IndexManagementService>(), _loggerFactory, _credential);

            // Check documents index - create if missing
            try
            {
                var documentCount = await documentsClient.GetDocumentCountAsync(cancellationToken);
                _logger.LogInformation("✓ Documents Index: Exists ({DocumentCount} documents)", documentCount.Value);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                _logger.LogInformation("Documents index not found - creating automatically...");
                await indexManagement.CreateDocumentsIndexAsync();
                _logger.LogInformation("✓ Documents Index: Created successfully");
            }

            // Check evaluaties index - create if missing
            try
            {
                var evaluatieCount = await evaluatiesClient.GetDocumentCountAsync(cancellationToken);
                _logger.LogInformation("✓ Evaluaties Index: Exists ({DocumentCount} documents)", evaluatieCount.Value);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                _logger.LogInformation("Evaluaties index not found - creating automatically...");
                await indexManagement.CreateEvaluatiesIndexAsync();
                _logger.LogInformation("✓ Evaluaties Index: Created successfully");
            }

            _logger.LogInformation("✓ Azure AI Search: Connected and indexes ready");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "✗ Azure AI Search: Failed");
            throw new InvalidOperationException("Azure AI Search is not accessible", ex);
        }
    }

    private async Task ValidateAzureOpenAIAsync(CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = _configuration["Azure:OpenAI:Endpoint"] 
                ?? throw new InvalidOperationException("OpenAI endpoint not configured");
            var apiKey = _configuration["Azure:OpenAI:ApiKey"];
            var deployment = _configuration["Azure:OpenAI:EmbeddingDeploymentName"] 
                ?? "text-embedding-3-large";

            OpenAIClient client;
            if (!string.IsNullOrWhiteSpace(apiKey))
                client = new OpenAIClient(new Uri(endpoint), new AzureKeyCredential(apiKey));
            else
                client = new OpenAIClient(new Uri(endpoint), _credential);

            // Generate minimal embedding to verify service
            var options = new EmbeddingsOptions(deployment, new[] { "health" });
            var result = await client.GetEmbeddingsAsync(options, cancellationToken);
            var embedding = result.Value.Data.FirstOrDefault();

            _logger.LogInformation("✓ Azure OpenAI: Connected (Deployment: {Deployment}, Dimension: {Dimension})", 
                deployment, embedding?.Embedding.Length ?? 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "✗ Azure OpenAI: Failed");
            throw new InvalidOperationException("Azure OpenAI is not accessible", ex);
        }
    }
}
