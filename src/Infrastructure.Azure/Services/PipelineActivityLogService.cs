using Azure;
using Azure.Core;
using Azure.Data.Tables;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Infrastructure.Azure.TableEntities;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.Services;

/// <summary>
/// Service for logging pipeline activity to Azure Table Storage.
/// Uses fire-and-forget pattern to avoid impacting pipeline performance.
/// </summary>
public class PipelineActivityLogService
{
    private readonly TableClient _tableClient;
    private readonly ILogger<PipelineActivityLogService> _logger;

    /// <summary>
    /// Creates an activity log service. Pass connectionString for key-based auth (local dev),
    /// or accountName + credential for managed identity (Azure Container Apps).
    /// </summary>
    public PipelineActivityLogService(
        string? connectionString,
        string tableName,
        ILogger<PipelineActivityLogService> logger,
        string? accountName = null,
        TokenCredential? credential = null)
    {
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            _tableClient = new TableClient(connectionString, tableName);
        }
        else if (!string.IsNullOrWhiteSpace(accountName) && credential != null)
        {
            _tableClient = new TableClient(
                new Uri($"https://{accountName}.table.core.windows.net"),
                tableName,
                credential);
        }
        else
        {
            throw new InvalidOperationException(
                "Either connectionString or (accountName + credential) must be provided.");
        }

        _tableClient.CreateIfNotExists();
    }

    /// <summary>
    /// Log a pipeline activity. Fire-and-forget - does not throw exceptions.
    /// </summary>
    public async Task LogAsync(PipelineActivity activity, CancellationToken ct = default)
    {
        try
        {
            var entity = MapToEntity(activity);
            await _tableClient.UpsertEntityAsync(entity, cancellationToken: ct);
            
            _logger.LogDebug("Logged activity: {Stage} - {Status} ({Duration}s)",
                activity.Stage, activity.Status, activity.DurationSeconds);
        }
        catch (Exception ex)
        {
            // Don't let logging failures break the pipeline
            _logger.LogError(ex, "Failed to log pipeline activity for {Stage}", activity.Stage);
        }
    }

    /// <summary>
    /// Query activities for a specific stage and time period.
    /// </summary>
    public async Task<List<PipelineActivity>> QueryActivitiesAsync(
        string stage,
        DateTime startDate,
        DateTime endDate,
        CancellationToken ct = default)
    {
        var activities = new List<PipelineActivity>();

        // Query each month partition in the date range
        var currentMonth = new DateTime(startDate.Year, startDate.Month, 1);
        var endMonth = new DateTime(endDate.Year, endDate.Month, 1);

        while (currentMonth <= endMonth)
        {
            var partitionKey = $"{stage}_{currentMonth:yyyy-MM}";
            var filter = TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey}");

            await foreach (var entity in _tableClient.QueryAsync<PipelineActivityEntity>(
                filter: filter,
                cancellationToken: ct))
            {
                if (entity.StartedAt >= startDate && entity.StartedAt <= endDate)
                {
                    activities.Add(MapToDomain(entity));
                }
            }

            currentMonth = currentMonth.AddMonths(1);
        }

        return activities.OrderByDescending(a => a.StartedAt).ToList();
    }

    /// <summary>
    /// Get recent activities across all stages (for dashboard).
    /// </summary>
    public async Task<List<PipelineActivity>> GetRecentActivitiesAsync(
        int count = 10,
        CancellationToken ct = default)
    {
        var activities = new List<PipelineActivity>();
        var currentMonth = DateTime.UtcNow;

        // Query current and previous month for all stages
        var stages = new[] { 
            PipelineStage.Discovery, 
            PipelineStage.Ingestion, 
            PipelineStage.Extraction, 
            PipelineStage.Generation, 
            PipelineStage.Indexing 
        };

        for (int monthOffset = 0; monthOffset < 2; monthOffset++)
        {
            var month = currentMonth.AddMonths(-monthOffset);
            
            foreach (var stage in stages)
            {
                var partitionKey = $"{stage}_{month:yyyy-MM}";
                var filter = TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey}");

                await foreach (var entity in _tableClient.QueryAsync<PipelineActivityEntity>(
                    filter: filter,
                    cancellationToken: ct))
                {
                    activities.Add(MapToDomain(entity));
                }
            }
        }

        return activities
            .OrderByDescending(a => a.StartedAt)
            .Take(count)
            .ToList();
    }

    /// <summary>
    /// Delete activities older than the specified date.
    /// </summary>
    public async Task<int> DeleteOldActivitiesAsync(DateTime cutoffDate, CancellationToken ct = default)
    {
        var deletedCount = 0;
        var stages = new[] { 
            PipelineStage.Discovery, 
            PipelineStage.Ingestion, 
            PipelineStage.Extraction, 
            PipelineStage.Generation, 
            PipelineStage.Indexing 
        };

        // Delete all partitions older than cutoff
        var cutoffMonth = new DateTime(cutoffDate.Year, cutoffDate.Month, 1);
        
        foreach (var stage in stages)
        {
            var currentMonth = new DateTime(2024, 1, 1); // Start from earliest possible data
            
            while (currentMonth < cutoffMonth)
            {
                var partitionKey = $"{stage}_{currentMonth:yyyy-MM}";
                var filter = TableClient.CreateQueryFilter($"PartitionKey eq {partitionKey}");

                var entitiesToDelete = new List<PipelineActivityEntity>();
                await foreach (var entity in _tableClient.QueryAsync<PipelineActivityEntity>(
                    filter: filter,
                    cancellationToken: ct))
                {
                    entitiesToDelete.Add(entity);
                }

                // Batch delete
                foreach (var entity in entitiesToDelete)
                {
                    try
                    {
                        await _tableClient.DeleteEntityAsync(entity.PartitionKey, entity.RowKey, cancellationToken: ct);
                        deletedCount++;
                    }
                    catch (RequestFailedException ex) when (ex.Status == 404)
                    {
                        // Already deleted
                    }
                }

                currentMonth = currentMonth.AddMonths(1);
            }
        }

        _logger.LogInformation("Deleted {Count} old activity records before {Date}", deletedCount, cutoffDate);
        return deletedCount;
    }

    private static PipelineActivityEntity MapToEntity(PipelineActivity activity)
    {
        var partitionKey = $"{activity.Stage}_{activity.StartedAt:yyyy-MM}";
        // Use RunId as RowKey so updates replace the same row instead of creating duplicates
        var rowKey = activity.RunId;

        return new PipelineActivityEntity
        {
            PartitionKey = partitionKey,
            RowKey = rowKey,
            RunId = activity.RunId,
            Stage = activity.Stage,
            StartedAt = activity.StartedAt,
            CompletedAt = activity.CompletedAt,
            DurationSeconds = activity.DurationSeconds,
            Status = activity.Status,
            TotalItems = activity.TotalItems,
            ProcessedItems = activity.ProcessedItems,
            FailedItems = activity.FailedItems,
            SkippedItems = activity.SkippedItems,
            ErrorMessage = activity.ErrorMessage,
            ErrorDetails = activity.ErrorDetails,
            Configuration = activity.Configuration,
            TriggeredBy = activity.TriggeredBy,
            Environment = activity.Environment
        };
    }

    private static PipelineActivity MapToDomain(PipelineActivityEntity entity)
    {
        return new PipelineActivity
        {
            RunId = entity.RunId,
            Stage = entity.Stage,
            StartedAt = entity.StartedAt,
            CompletedAt = entity.CompletedAt,
            DurationSeconds = entity.DurationSeconds,
            Status = entity.Status,
            TotalItems = entity.TotalItems,
            ProcessedItems = entity.ProcessedItems,
            FailedItems = entity.FailedItems,
            SkippedItems = entity.SkippedItems,
            ErrorMessage = entity.ErrorMessage,
            ErrorDetails = entity.ErrorDetails,
            Configuration = entity.Configuration,
            TriggeredBy = entity.TriggeredBy,
            Environment = entity.Environment
        };
    }
}
