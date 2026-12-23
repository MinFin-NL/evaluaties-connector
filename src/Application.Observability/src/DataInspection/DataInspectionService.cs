using Azure.Core;
using Azure.Data.Tables;
using EvaluatiesConnector.Application.Observability.DataInspection.Models;
using EvaluatiesConnector.Infrastructure.Azure;
using EvaluatiesConnector.Infrastructure.Azure.Index;
using EvaluatiesConnector.Infrastructure.Azure.Services;
using EvaluatiesConnector.Infrastructure.Azure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Observability.DataInspection;

/// <summary>
/// High-level service for inspecting system data state.
/// Provides read-only access to Table Storage, Blob Storage, and Search Indexes.
/// Used by admin interfaces for operational visibility.
/// Supports key-optional auth: uses API keys/connection strings when configured, falls back to DefaultAzureCredential.
/// </summary>
public class DataInspectionService
{
    private readonly IConfiguration _config;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DataInspectionService> _logger;
    private readonly TokenCredential _credential;

    public DataInspectionService(
        IConfiguration config,
        ILoggerFactory loggerFactory,
        TokenCredential? credential = null)
    {
        _config = config;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<DataInspectionService>();
        _credential = credential ?? AzureCredentialFactory.Default;
    }

    /// <summary>
    /// Inspects Table Storage state and discovery tables.
    /// </summary>
    public async Task<TableStorageInspection> GetTableStorageInspectionAsync()
    {
        _logger.LogInformation("Inspecting Table Storage...");

        var connectionString = _config["Azure:Storage:ConnectionString"];
        var accountName = _config["Azure:Storage:AccountName"];
        var metadataTableName = _config["Azure:Storage:MetadataTableName"]!;

        var tableLogger = _loggerFactory.CreateLogger<EvaluationMetadataTableService>();
        var tableService = new EvaluationMetadataTableService(
            connectionString,
            metadataTableName,
            tableLogger,
            accountName,
            _credential);

        var metadataEntities = new List<TableEntity>();
        await foreach (var entity in tableService.QueryAllMetadataEntitiesAsync())
        {
            metadataEntities.Add(entity);
        }

        _logger.LogInformation("Table Storage inspection complete: {MetadataCount} metadata entities",
            metadataEntities.Count);

        return new TableStorageInspection
        {
            StateEntities = metadataEntities,
            DiscoveryEntities = new List<TableEntity>() // Empty - discovery is now part of state
        };
    }

    /// <summary>
    /// Inspects Blob Storage container structure.
    /// </summary>
    public async Task<BlobStorageInspection> GetBlobStorageInspectionAsync()
    {
        _logger.LogInformation("Inspecting Blob Storage...");

        var connectionString = _config["Azure:Storage:ConnectionString"];
        var accountName = _config["Azure:Storage:AccountName"];
        var container = _config["Azure:Storage:PipelineContainer"]!;
        var blobLogger = _loggerFactory.CreateLogger<BlobStorageService>();
        
        var blobService = new BlobStorageService(connectionString, container, blobLogger, accountName, _credential);
        await blobService.EnsureContainerExistsAsync();

        var allFiles = await blobService.ListAsync("");
        var filesList = allFiles.ToList();

        var folderStructure = new Dictionary<string, List<string>>();
        foreach (var file in filesList)
        {
            var parts = file.Split('/');
            if (parts.Length >= 1)
            {
                var folder = parts[0];
                if (!folderStructure.ContainsKey(folder))
                {
                    folderStructure[folder] = new List<string>();
                }
                // Store the relative path from the evaluation folder
                var relativePath = parts.Length > 1 ? string.Join("/", parts.Skip(1)) : file;
                folderStructure[folder].Add(relativePath);
            }
        }

        _logger.LogInformation("Blob Storage inspection complete: {TotalFiles} files in {TotalFolders} folders",
            filesList.Count, folderStructure.Count);

        return new BlobStorageInspection
        {
            FolderStructure = folderStructure,
            TotalFiles = filesList.Count
        };
    }

    /// <summary>
    /// Inspects Search Index statistics (document counts).
    /// </summary>
    public async Task<SearchIndexInspection> GetSearchIndexesInspectionAsync()
    {
        _logger.LogInformation("Inspecting Search Indexes...");

        var evaluatiesIndexName = _config["Azure:Search:EvaluatiesIndexName"] ?? "evaluaties-index";
        var documentsIndexName = _config["Azure:Search:DocumentsIndexName"] ?? "documents-index";

        var evaluatiesLogger = _loggerFactory.CreateLogger<SearchIndexService>();
        var documentsLogger = _loggerFactory.CreateLogger<SearchIndexService>();

        var evaluatiesService = new SearchIndexService(_config, evaluatiesIndexName, evaluatiesLogger, _credential);
        var documentsService = new SearchIndexService(_config, documentsIndexName, documentsLogger, _credential);

        var countTasks = await Task.WhenAll(
            evaluatiesService.GetDocumentCountAsync(),
            documentsService.GetDocumentCountAsync()
        );

        _logger.LogInformation("Search Index inspection complete: {EvalCount} evaluaties, {DocCount} document chunks",
            countTasks[0], countTasks[1]);

        return new SearchIndexInspection
        {
            EvaluatiesIndexName = evaluatiesIndexName,
            EvaluatiesDocumentCount = countTasks[0],
            DocumentsIndexName = documentsIndexName,
            DocumentsDocumentCount = countTasks[1]
        };
    }

    /// <summary>
    /// Builds a tree structure from blob folder structure for UI display.
    /// </summary>
    public HashSet<BlobTreeNode> BuildBlobTree(BlobStorageInspection inspection)
    {
        return inspection.FolderStructure
            .OrderBy(kvp => kvp.Key)
            .Select(kvp => new BlobTreeNode
            {
                Name = kvp.Key,
                IsFolder = true,
                FileCount = kvp.Value.Count,
                Children = BuildSubfolderTree(kvp.Value)
            })
            .ToHashSet();
    }

    private HashSet<BlobTreeNode> BuildSubfolderTree(List<string> paths)
    {
        var result = new HashSet<BlobTreeNode>();
        var subfolderGroups = new Dictionary<string, List<string>>();

        foreach (var path in paths)
        {
            var parts = path.Split('/');
            if (parts.Length > 1)
            {
                // Has subfolder: hauptrapport/artifact.pdf
                var subfolder = parts[0];
                if (!subfolderGroups.ContainsKey(subfolder))
                {
                    subfolderGroups[subfolder] = new List<string>();
                }
                subfolderGroups[subfolder].Add(parts[parts.Length - 1]); // Just the filename
            }
            else
            {
                // Direct file in evaluation folder: state.json
                result.Add(new BlobTreeNode
                {
                    Name = path,
                    IsFolder = false,
                    FileCount = 0,
                    Children = new HashSet<BlobTreeNode>()
                });
            }
        }

        // Create subfolder nodes
        foreach (var (subfolder, files) in subfolderGroups.OrderBy(kvp => kvp.Key))
        {
            result.Add(new BlobTreeNode
            {
                Name = subfolder,
                IsFolder = true,
                FileCount = files.Count,
                Children = files
                    .Select(f => new BlobTreeNode
                    {
                        Name = f,
                        IsFolder = false,
                        FileCount = 0,
                        Children = new HashSet<BlobTreeNode>()
                    })
                    .OrderBy(n => n.Name)
                    .ToHashSet()
            });
        }

        return result;
    }

    /// <summary>
    /// Gets a temporary download URL for a specific blob file.
    /// </summary>
    public async Task<string?> GetBlobDownloadUrlAsync(string evaluationId, string? subfolder, string filename)
    {
        var connectionString = _config["Azure:Storage:ConnectionString"];
        var accountName = _config["Azure:Storage:AccountName"];
        var container = _config["Azure:Storage:PipelineContainer"]!;
        var blobLogger = _loggerFactory.CreateLogger<BlobStorageService>();
        
        var blobService = new BlobStorageService(connectionString, container, blobLogger, accountName, _credential);
        
        var path = string.IsNullOrEmpty(subfolder) 
            ? $"{evaluationId}/{filename}"
            : $"{evaluationId}/{subfolder}/{filename}";
        
        return await blobService.GetDownloadUrlAsync(path);
    }
}
