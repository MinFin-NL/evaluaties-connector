using EvaluatiesConnector.Infrastructure.Azure.Storage;
using EvaluatiesConnector.Infrastructure.Azure.Services;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Application.Ingestion.src.Utilities;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Application.Ingestion.src.Storage;

/// <summary>
///     Service for managing evaluation data in Azure Storage.
///     Uses Table Storage for metadata and Blob Storage for artifacts.
/// </summary>
public class EvaluationStorageService
{
    private readonly BlobStorageService _blobStorage;
    private readonly EvaluationMetadataTableService _tableService;
    private readonly ILogger<EvaluationStorageService> _logger;

    public EvaluationStorageService(
        BlobStorageService blobStorage,
        EvaluationMetadataTableService tableService,
        ILogger<EvaluationStorageService> logger)
    {
        _blobStorage = blobStorage;
        _tableService = tableService;
        _logger = logger;
        _logger.LogInformation("Initialized EvaluationStorageService with Table Storage");
    }

    #region Metadata Operations (Table Storage)

    public Task<IngestionState?> LoadMetadataAsync(string evaluationId, CancellationToken ct = default)
    {
        return _tableService.GetMetadataAsync(evaluationId, ct);
    }

    public Task SaveMetadataAsync(IngestionState state, CancellationToken ct = default)
    {
        return _tableService.UpsertMetadataAsync(state, ct);
    }

    public Task<List<string>> GetAllEvaluationIdsAsync(CancellationToken ct = default)
    {
        return _tableService.GetAllEvaluationIdsAsync(ct);
    }

    public Task DeleteMetadataAsync(string evaluationId, CancellationToken ct = default)
    {
        return _tableService.DeleteMetadataAsync(evaluationId, ct);
    }

    #endregion

    #region Blob Storage Operations (For artifacts, parsed docs, chunks)

    public Task EnsureContainerExistsAsync(CancellationToken ct = default)
    {
        return _blobStorage.EnsureContainerExistsAsync(ct);
    }

    public Task<string> SaveJsonAsync<T>(string path, T data, CancellationToken ct = default)
    {
        _logger.LogInformation("Saving evaluation data to: {Path}", path);
        return _blobStorage.UploadJsonAsync(path, data, ct);
    }

    public Task<T?> LoadJsonAsync<T>(string path, CancellationToken ct = default)
    {
        return _blobStorage.DownloadJsonAsync<T>(path, ct);
    }

    public Task<string> SaveBytesAsync(string path, byte[] data, CancellationToken ct = default)
    {
        return _blobStorage.UploadBytesAsync(path, data, ct);
    }

    public Task<bool> ExistsAsync(string path, CancellationToken ct = default)
    {
        return _blobStorage.ExistsAsync(path, ct);
    }

    public async Task<IEnumerable<string>> ListFilesAsync(string directoryPath, string pattern = "*", CancellationToken ct = default)
    {
        var allBlobs = await _blobStorage.ListAsync(directoryPath, ct);
        
        // Apply pattern matching
        if (pattern == "*")
            return allBlobs;

        return allBlobs.Where(path => MatchesPattern(path, pattern));
    }

    public Task DeleteFolderAsync(string folderPath, CancellationToken ct = default)
    {
        return _blobStorage.DeletePrefixAsync(folderPath, ct);
    }

    /// <summary>
    /// Uploads a parsed document (AnalyzedDocument) for an evaluation artifact.
    /// Domain-specific method that constructs the proper path and uploads.
    /// </summary>
    public Task<string> UploadParsedDocumentAsync(string evaluationId, string artifactName, object analyzedDocument, CancellationToken ct = default)
    {
        var path = EvaluationPathUtility.GetParsedDocumentPath(evaluationId, artifactName);
        _logger.LogInformation("Uploading parsed document to {Path}", path);
        return _blobStorage.UploadJsonAsync(path, analyzedDocument, ct);
    }

    /// <summary>
    /// Delete all blobs in the container. Use with extreme caution!
    /// </summary>
    public Task<int> DeleteAllBlobsAsync(CancellationToken ct = default)
    {
        return _blobStorage.DeleteAllAsync(ct);
    }

    #endregion

    private static bool MatchesPattern(string path, string pattern)
    {
        if (pattern == "*") return true;
        
        // Handle patterns like "*/filename.ext" (e.g., "*/state.json", "*/discovery.json")
        if (pattern.StartsWith("*/"))
        {
            var expectedFilename = pattern.Substring(2); // Remove "*/"
            return path.EndsWith("/" + expectedFilename, StringComparison.OrdinalIgnoreCase);
        }
        
        // Handle patterns like "*suffix" (e.g., "*chunks.json", "*-chunks.json")
        if (pattern.StartsWith("*"))
        {
            var suffix = pattern.Substring(1);
            return path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
        }

        // Exact match on filename
        var fileName = Path.GetFileName(path);
        return fileName.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }
}
