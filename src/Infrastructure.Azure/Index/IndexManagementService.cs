using Azure.Core;
using Azure.Search.Documents.Indexes.Models;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.Index;

/// <summary>
///     Service for managing Azure AI Search indexes - creation, updating, and schema management.
/// </summary>
public class IndexManagementService
{
    private readonly IConfiguration _config;
    private readonly ILogger<IndexManagementService> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TokenCredential? _credential;

    public IndexManagementService(IConfiguration config, ILogger<IndexManagementService> logger, ILoggerFactory loggerFactory, TokenCredential? credential = null)
    {
        _config = config;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _credential = credential;
    }

    /// <summary>
    ///     Create or update the documents index (chunk-level search).
    /// </summary>
    public async Task<bool> CreateDocumentsIndexAsync(bool forceRecreate = false)
    {
        try
        {
            _logger.LogInformation("Creating/updating documents index...");

            var searchEndpoint = _config["Azure:Search:Endpoint"];
            var indexName = _config["Azure:Search:DocumentsIndexName"];

            if (string.IsNullOrEmpty(searchEndpoint) || string.IsNullOrEmpty(indexName))
            {
                _logger.LogError("Azure Search not configured");
                _logger.LogError(
                    "Please set Azure:Search:Endpoint and Azure:Search:DocumentsIndexName in appsettings.json");
                return false;
            }

            var searchLogger = _loggerFactory.CreateLogger<SearchIndexService>();
            var searchService = new SearchIndexService(_config, indexName, searchLogger, _credential);

            // Create index using schema
            var index = DocumentsIndexSchema.Create(indexName);
            await searchService.CreateOrUpdateIndexAsync(index, forceRecreate);

            _logger.LogInformation("Documents index creation complete");
            _logger.LogInformation("Index name: {IndexName}", indexName);
            _logger.LogInformation("Endpoint: {Endpoint}", searchEndpoint);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating documents index");
            return false;
        }
    }

    /// <summary>
    ///     Create or update the evaluaties index (metadata-level search).
    /// </summary>
    public async Task<bool> CreateEvaluatiesIndexAsync(bool forceRecreate = false)
    {
        try
        {
            _logger.LogInformation("Creating/updating evaluaties index...");

            var searchEndpoint = _config["Azure:Search:Endpoint"];
            var indexName = _config["Azure:Search:EvaluatiesIndexName"];

            if (string.IsNullOrEmpty(searchEndpoint) || string.IsNullOrEmpty(indexName))
            {
                _logger.LogError("Azure Search not configured");
                _logger.LogError(
                    "Please set Azure:Search:Endpoint and Azure:Search:EvaluatiesIndexName in appsettings.json");
                return false;
            }

            var searchLogger = _loggerFactory.CreateLogger<SearchIndexService>();
            var searchService = new SearchIndexService(_config, indexName, searchLogger, _credential);

            // Create index using schema
            var index = EvaluatiesIndexSchema.Create(indexName);
            await searchService.CreateOrUpdateIndexAsync(index, forceRecreate);

            _logger.LogInformation("Evaluaties index creation complete");
            _logger.LogInformation("Index name: {IndexName}", indexName);
            _logger.LogInformation("Endpoint: {Endpoint}", searchEndpoint);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating evaluaties index");
            return false;
        }
    }
}
