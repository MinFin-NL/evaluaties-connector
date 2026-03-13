using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.Storage;

/// <summary>
///     Thin wrapper around Azure Blob Storage SDK.
///     Provides generic blob operations without domain-specific knowledge.
/// </summary>
public class BlobStorageService
{
    /// <summary>
    /// Validates Azure Blob Storage configuration.
    /// </summary>
    public static ValidationResult Validate(IConfiguration config)
    {
        var connectionString = config["Azure:Storage:ConnectionString"];
        var accountName = config["Azure:Storage:AccountName"];
        var containerName = config["Azure:Storage:PipelineContainer"];

        if (string.IsNullOrEmpty(connectionString) && string.IsNullOrEmpty(accountName))
            return ValidationResult.Failure("Azure Storage not configured. Set either Azure:Storage:ConnectionString (key-based) or Azure:Storage:AccountName (managed identity) in appsettings.json");

        if (string.IsNullOrEmpty(containerName))
            return ValidationResult.Failure("Azure Storage pipeline container not configured. Please set Azure:Storage:PipelineContainer in appsettings.json");

        return ValidationResult.Success();
    }

    private readonly BlobServiceClient _blobServiceClient;
    private readonly string _containerName;
    private readonly ILogger<BlobStorageService> _logger;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly bool _useManagedIdentity;

    /// <summary>
    /// Creates a BlobStorageService. Pass connectionString for key-based auth (local dev),
    /// or accountName + credential for managed identity (Azure Container Apps).
    /// </summary>
    public BlobStorageService(string? connectionString, string containerName, ILogger<BlobStorageService> logger,
        string? accountName = null, TokenCredential? credential = null)
    {
        _logger = logger;
        _containerName = containerName;

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            _blobServiceClient = new BlobServiceClient(connectionString);
            _useManagedIdentity = false;
        }
        else if (!string.IsNullOrWhiteSpace(accountName) && credential != null)
        {
            _blobServiceClient = new BlobServiceClient(
                new Uri($"https://{accountName}.blob.core.windows.net"), credential);
            _useManagedIdentity = true;
        }
        else
        {
            throw new InvalidOperationException(
                "Either connectionString or (accountName + credential) must be provided.");
        }

        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        _logger.LogInformation("Initialized BlobStorageService for container: {Container} (ManagedIdentity: {UseMI})",
            containerName, _useManagedIdentity);
    }

    /// <summary>
    /// Ensures the container exists, creating it if necessary.
    /// </summary>
    public async Task EnsureContainerExistsAsync(CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        await containerClient.CreateIfNotExistsAsync(cancellationToken: ct);
        _logger.LogInformation("Blob container {ContainerName} ready", _containerName);
    }

    /// <summary>
    /// Uploads JSON data to the specified path.
    /// </summary>
    public async Task<string> UploadJsonAsync<T>(string path, T data, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var normalizedPath = NormalizePath(path);
        var blobClient = containerClient.GetBlobClient(normalizedPath);

        _logger.LogDebug("Uploading JSON to: {Path}", normalizedPath);

        var json = JsonSerializer.Serialize(data, _jsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);

        using var stream = new MemoryStream(bytes);
        await blobClient.UploadAsync(stream, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = "application/json",
                ContentEncoding = "utf-8"
            }
        }, ct);

        _logger.LogDebug("Uploaded JSON to: {Path}, Size: {SizeKB} KB", path, bytes.Length / 1024.0);
        return blobClient.Uri.ToString();
    }

    /// <summary>
    /// Downloads JSON data from the specified path.
    /// </summary>
    public async Task<T?> DownloadJsonAsync<T>(string path, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var blobClient = containerClient.GetBlobClient(NormalizePath(path));

        if (!await blobClient.ExistsAsync(ct))
        {
            _logger.LogDebug("Blob not found: {Path}", path);
            return default;
        }

        var response = await blobClient.DownloadContentAsync(ct);
        var json = response.Value.Content.ToString();

        return JsonSerializer.Deserialize<T>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    /// <summary>
    /// Uploads binary data to the specified path.
    /// </summary>
    public async Task<string> UploadBytesAsync(string path, byte[] data, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var blobClient = containerClient.GetBlobClient(NormalizePath(path));

        using var stream = new MemoryStream(data);
        await blobClient.UploadAsync(stream, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders
            {
                ContentType = GetContentType(path)
            }
        }, ct);

        _logger.LogDebug("Uploaded bytes to: {Path}, Size: {SizeKB} KB", path, data.Length / 1024.0);
        return blobClient.Uri.ToString();
    }

    /// <summary>
    /// Downloads binary data from the specified path.
    /// </summary>
    public async Task<byte[]?> DownloadBytesAsync(string path, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var blobClient = containerClient.GetBlobClient(NormalizePath(path));

        if (!await blobClient.ExistsAsync(ct))
        {
            _logger.LogDebug("Blob not found: {Path}", path);
            return null;
        }

        var response = await blobClient.DownloadContentAsync(ct);
        return response.Value.Content.ToArray();
    }

    /// <summary>
    /// Checks if a blob exists at the specified path.
    /// </summary>
    public async Task<bool> ExistsAsync(string path, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var blobClient = containerClient.GetBlobClient(NormalizePath(path));
        return await blobClient.ExistsAsync(ct);
    }

    /// <summary>
    /// Lists all blobs with the specified prefix.
    /// </summary>
    public async Task<IEnumerable<string>> ListAsync(string prefix = "", CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var normalizedPrefix = NormalizePath(prefix);
        
        if (!string.IsNullOrEmpty(normalizedPrefix) && !normalizedPrefix.EndsWith('/'))
            normalizedPrefix += '/';

        var blobs = new List<string>();
        await foreach (var blobItem in containerClient.GetBlobsAsync(prefix: normalizedPrefix, cancellationToken: ct))
        {
            blobs.Add(blobItem.Name);
        }

        _logger.LogDebug("Listed {Count} blobs with prefix: {Prefix}", blobs.Count, prefix);
        return blobs;
    }

    /// <summary>
    /// Deletes a blob at the specified path.
    /// </summary>
    public async Task DeleteAsync(string path, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var blobClient = containerClient.GetBlobClient(NormalizePath(path));
        await blobClient.DeleteIfExistsAsync(cancellationToken: ct);
        _logger.LogDebug("Deleted blob: {Path}", path);
    }

    /// <summary>
    /// Deletes all blobs with the specified prefix.
    /// </summary>
    public async Task<int> DeletePrefixAsync(string prefix, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var normalizedPrefix = NormalizePath(prefix);
        
        if (!string.IsNullOrEmpty(normalizedPrefix) && !normalizedPrefix.EndsWith('/'))
            normalizedPrefix += '/';

        var deleteCount = 0;
        await foreach (var blobItem in containerClient.GetBlobsAsync(prefix: normalizedPrefix, cancellationToken: ct))
        {
            var blobClient = containerClient.GetBlobClient(blobItem.Name);
            await blobClient.DeleteIfExistsAsync(cancellationToken: ct);
            deleteCount++;
        }

        _logger.LogInformation("Deleted {Count} blobs with prefix: {Prefix}", deleteCount, prefix);
        return deleteCount;
    }

    /// <summary>
    /// Deletes all blobs in the container. Use with extreme caution!
    /// </summary>
    public async Task<int> DeleteAllAsync(CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var deletedCount = 0;

        _logger.LogWarning("Starting deletion of ALL blobs in container: {Container}", _containerName);

        await foreach (var blobItem in containerClient.GetBlobsAsync(cancellationToken: ct))
        {
            var blobClient = containerClient.GetBlobClient(blobItem.Name);
            await blobClient.DeleteIfExistsAsync(cancellationToken: ct);
            deletedCount++;
            
            if (deletedCount % 100 == 0)
            {
                _logger.LogInformation("Deleted {Count} blobs so far...", deletedCount);
            }
        }

        _logger.LogWarning("Deleted {TotalCount} blobs from container: {Container}", deletedCount, _containerName);
        return deletedCount;
    }

    /// <summary>
    /// Generates a temporary download URL with SAS token for a blob.
    /// </summary>
    public async Task<string?> GetDownloadUrlAsync(string path, TimeSpan? expiresIn = null, CancellationToken ct = default)
    {
        var containerClient = _blobServiceClient.GetBlobContainerClient(_containerName);
        var blobClient = containerClient.GetBlobClient(NormalizePath(path));

        if (!await blobClient.ExistsAsync(ct))
        {
            _logger.LogDebug("Blob not found for download URL: {Path}", path);
            return null;
        }

        var expiry = expiresIn ?? TimeSpan.FromHours(1);

        // Generate SAS token valid for 1 hour by default
        var sasBuilder = new BlobSasBuilder
        {
            BlobContainerName = _containerName,
            BlobName = NormalizePath(path),
            Resource = "b",
            StartsOn = DateTimeOffset.UtcNow.AddMinutes(-5),
            ExpiresOn = DateTimeOffset.UtcNow.Add(expiry)
        };
        sasBuilder.SetPermissions(BlobSasPermissions.Read);

        if (_useManagedIdentity)
        {
            // Use UserDelegationKey-based SAS (no account key needed)
            var delegationKey = await _blobServiceClient.GetUserDelegationKeyAsync(
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.Add(expiry),
                ct);

            var sasUri = new BlobUriBuilder(blobClient.Uri)
            {
                Sas = sasBuilder.ToSasQueryParameters(delegationKey.Value, _blobServiceClient.AccountName)
            };
            return sasUri.ToUri().ToString();
        }
        else
        {
            // Use account-key-based SAS (connection string contains the key)
            var sasToken = blobClient.GenerateSasUri(sasBuilder);
            return sasToken.ToString();
        }
    }

    private static string NormalizePath(string path)
    {
        return path.Replace('\\', '/');
    }

    private static string GetContentType(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".pdf" => "application/pdf",
            ".json" => "application/json",
            ".txt" => "text/plain",
            _ => "application/octet-stream"
        };
    }
}
