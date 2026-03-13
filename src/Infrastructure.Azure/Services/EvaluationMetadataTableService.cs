using Azure;
using Azure.Core;
using Azure.Data.Tables;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Infrastructure.Azure.TableEntities;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.Services;

/// <summary>
/// Service for managing evaluation metadata and state in Azure Table Storage.
/// </summary>
public class EvaluationMetadataTableService
{
    private readonly TableClient _metadataTableClient;
    private readonly ILogger<EvaluationMetadataTableService> _logger;

    /// <summary>
    /// Creates a table service. Pass connectionString for key-based auth (local dev),
    /// or accountName + credential for managed identity (Azure Container Apps).
    /// </summary>
    public EvaluationMetadataTableService(
        string? connectionString,
        string metadataTableName,
        ILogger<EvaluationMetadataTableService> logger,
        string? accountName = null,
        TokenCredential? credential = null)
    {
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            _metadataTableClient = new TableClient(connectionString, metadataTableName);
        }
        else if (!string.IsNullOrWhiteSpace(accountName) && credential != null)
        {
            _metadataTableClient = new TableClient(
                new Uri($"https://{accountName}.table.core.windows.net"),
                metadataTableName,
                credential);
        }
        else
        {
            throw new InvalidOperationException(
                "Either connectionString or (accountName + credential) must be provided.");
        }

        // Create table if it doesn't exist
        _metadataTableClient.CreateIfNotExists();
    }

    #region Metadata Operations

    // Azure Table Storage's minimum valid date (based on Windows FILETIME structure)
    // Used as sentinel value for null DateTime in entities since Azure doesn't support true nullable DateTime
    private static readonly DateTime AzureMinDate = new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Get the current metadata for an evaluation.
    /// </summary>
    public async Task<IngestionState?> GetMetadataAsync(string evaluationId, CancellationToken ct = default)
    {
        try
        {
            var response = await _metadataTableClient.GetEntityAsync<EvaluationStateEntity>(
                evaluationId, 
                evaluationId, 
                cancellationToken: ct);

            return MapToIngestionState(response.Value);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    /// <summary>
    /// Save or update the metadata for an evaluation.
    /// </summary>
    public async Task UpsertMetadataAsync(IngestionState state, CancellationToken ct = default)
    {
        var entity = MapToStateEntity(state);
        await _metadataTableClient.UpsertEntityAsync(entity, cancellationToken: ct);
        
        _logger.LogDebug("Upserted state for evaluation {EvaluationId}", state.EvaluationId);
    }

    /// <summary>
    /// Query metadata with a filter (e.g., find evaluations needing processing).
    /// </summary>
    public async Task<List<IngestionState>> QueryMetadataAsync(
        string? filter = null,
        CancellationToken ct = default)
    {
        var states = new List<IngestionState>();
        await foreach (var entity in _metadataTableClient.QueryAsync<EvaluationStateEntity>(
            filter: filter,
            cancellationToken: ct))
        {
            states.Add(MapToIngestionState(entity));
        }

        return states;
    }

    /// <summary>
    /// Get all evaluation IDs that have metadata entries.
    /// </summary>
    public async Task<List<string>> GetAllEvaluationIdsAsync(CancellationToken ct = default)
    {
        var ids = new List<string>();
        await foreach (var entity in _metadataTableClient.QueryAsync<EvaluationStateEntity>(
            select: new[] { "PartitionKey" },
            cancellationToken: ct))
        {
            ids.Add(entity.PartitionKey);
        }

        return ids;
    }

    /// <summary>
    /// Delete the metadata for an evaluation (hard delete).
    /// </summary>
    public async Task DeleteMetadataAsync(string evaluationId, CancellationToken ct = default)
    {
        try
        {
            await _metadataTableClient.DeleteEntityAsync(evaluationId, evaluationId, cancellationToken: ct);
            _logger.LogDebug("Deleted metadata for evaluation {EvaluationId}", evaluationId);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            _logger.LogDebug("Metadata not found for evaluation {EvaluationId} (already deleted)", evaluationId);
        }
    }

    #endregion

    #region Administrative Operations

    /// <summary>
    /// Delete all metadata records (for testing/reset). Returns count of deleted records.
    /// </summary>
    public async Task<int> DeleteAllMetadataAsync(CancellationToken ct = default)
    {
        _logger.LogWarning("Deleting ALL table data by deleting individual entities");

        var metadataCount = 0;

        // Delete all metadata entities
        await foreach (var entity in _metadataTableClient.QueryAsync<TableEntity>(cancellationToken: ct))
        {
            try
            {
                await _metadataTableClient.DeleteEntityAsync(entity.PartitionKey, entity.RowKey, cancellationToken: ct);
                metadataCount++;
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Already deleted, continue
                _logger.LogDebug("Metadata entity {PartitionKey}/{RowKey} already deleted", entity.PartitionKey, entity.RowKey);
            }
        }

        _logger.LogInformation("Deleted {MetadataCount} metadata records", metadataCount);

        return metadataCount;
    }

    /// <summary>
    /// Query all metadata table entities (for data inspection).
    /// Returns raw TableEntity objects without deserialization.
    /// </summary>
    public IAsyncEnumerable<TableEntity> QueryAllMetadataEntitiesAsync(CancellationToken ct = default)
    {
        return _metadataTableClient.QueryAsync<TableEntity>(cancellationToken: ct);
    }

    #endregion

    #region Mapping Methods

    private static IngestionState MapToIngestionState(EvaluationStateEntity entity)
    {
        return new IngestionState
        {
            EvaluationId = entity.EvaluationId,
            ContentHash = entity.ContentHash,
            // Discovery metadata
            Title = entity.Title,
            AdditionalInfo = entity.AdditionalInfo,
            SourceUrl = entity.SourceUrl,
            ResearchType = entity.ResearchType,
            CompletionYear = entity.CompletionYear,
            Departments = entity.Departments,
            Chapter = entity.Chapter,
            Language = entity.Language,
            CrawledAt = entity.CrawledAt,
            ParsedAt = entity.ParsedAt,
            // Artifacts
            ArtifactUrls = entity.GetArtifactUrls(),
            ArtifactIds = entity.GetArtifactIds(),
            ArtifactNames = entity.GetArtifactNames(),
            Status = entity.Status,
            // Map Azure's sentinel date back to null for domain model
            IngestedAt = entity.IngestedAt.HasValue && entity.IngestedAt.Value > AzureMinDate 
                ? entity.IngestedAt 
                : null,
            ExtractedAt = entity.ExtractedAt.HasValue && entity.ExtractedAt.Value > AzureMinDate 
                ? entity.ExtractedAt 
                : null,
            GeneratedAt = entity.GeneratedAt.HasValue && entity.GeneratedAt.Value > AzureMinDate 
                ? entity.GeneratedAt 
                : null,
            IndexedAt = entity.IndexedAt.HasValue && entity.IndexedAt.Value > AzureMinDate 
                ? entity.IndexedAt 
                : null,
            DeletedAt = entity.DeletedAt.HasValue && entity.DeletedAt.Value > AzureMinDate 
                ? entity.DeletedAt 
                : null
        };
    }

    private static EvaluationStateEntity MapToStateEntity(IngestionState state)
    {
        var entity = new EvaluationStateEntity
        {
            PartitionKey = state.EvaluationId,
            RowKey = state.EvaluationId,
            EvaluationId = state.EvaluationId,
            ContentHash = state.ContentHash,
            // Discovery metadata
            Title = state.Title,
            AdditionalInfo = state.AdditionalInfo,
            SourceUrl = state.SourceUrl,
            ResearchType = state.ResearchType,
            CompletionYear = state.CompletionYear,
            Departments = state.Departments,
            Chapter = state.Chapter,
            Language = state.Language,
            CrawledAt = state.CrawledAt.HasValue ? DateTime.SpecifyKind(state.CrawledAt.Value, DateTimeKind.Utc) : null,
            ParsedAt = state.ParsedAt.HasValue ? DateTime.SpecifyKind(state.ParsedAt.Value, DateTimeKind.Utc) : null,
            // Status and timestamps - map null to Azure's minimum valid date as sentinel
            Status = state.Status,
            IngestedAt = state.IngestedAt.HasValue ? DateTime.SpecifyKind(state.IngestedAt.Value, DateTimeKind.Utc) : AzureMinDate,
            ExtractedAt = state.ExtractedAt.HasValue ? DateTime.SpecifyKind(state.ExtractedAt.Value, DateTimeKind.Utc) : AzureMinDate,
            GeneratedAt = state.GeneratedAt.HasValue ? DateTime.SpecifyKind(state.GeneratedAt.Value, DateTimeKind.Utc) : AzureMinDate,
            IndexedAt = state.IndexedAt.HasValue ? DateTime.SpecifyKind(state.IndexedAt.Value, DateTimeKind.Utc) : AzureMinDate,
            DeletedAt = state.DeletedAt.HasValue ? DateTime.SpecifyKind(state.DeletedAt.Value, DateTimeKind.Utc) : AzureMinDate
        };

        entity.SetArtifactUrls(state.ArtifactUrls);
        entity.SetArtifactIds(state.ArtifactIds);
        entity.SetArtifactNames(state.ArtifactNames);

        return entity;
    }

    #endregion
}
