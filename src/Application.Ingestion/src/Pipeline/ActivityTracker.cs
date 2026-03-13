using System.Text.Json;
using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Infrastructure.Azure.Services;

namespace EvaluatiesConnector.Application.Ingestion.src.Pipeline;

/// <summary>
/// Helper for tracking pipeline stage activity.
/// Simplifies start/complete logging pattern.
/// </summary>
public class ActivityTracker : IAsyncDisposable
{
    private readonly PipelineActivityLogService _activityLog;
    private readonly PipelineActivity _activity;
    private readonly DateTime _startTime;
    private bool _completed;

    public ActivityTracker(
        PipelineActivityLogService activityLog,
        string runId,
        string stage,
        string triggeredBy = "Manual",
        object? configuration = null)
    {
        _activityLog = activityLog;
        _startTime = DateTime.UtcNow;
        
        _activity = new PipelineActivity
        {
            RunId = runId,
            Stage = stage,
            StartedAt = _startTime,
            Status = ActivityStatus.Running,
            TriggeredBy = triggeredBy,
            Configuration = configuration != null 
                ? JsonSerializer.Serialize(configuration) 
                : null
        };
    }

    /// <summary>
    /// Start activity logging (fire-and-forget).
    /// </summary>
    public async Task StartAsync()
    {
        await _activityLog.LogAsync(_activity);
    }

    /// <summary>
    /// Complete activity with success status.
    /// </summary>
    public async Task CompleteAsync(
        int totalItems = 0,
        int processedItems = 0,
        int failedItems = 0,
        int skippedItems = 0,
        string? additionalInfo = null)
    {
        _completed = true;
        _activity.CompletedAt = DateTime.UtcNow;
        _activity.DurationSeconds = (_activity.CompletedAt.Value - _startTime).TotalSeconds;
        _activity.Status = failedItems > 0 ? ActivityStatus.PartialSuccess : ActivityStatus.Success;
        _activity.TotalItems = totalItems;
        _activity.ProcessedItems = processedItems;
        _activity.FailedItems = failedItems;
        _activity.SkippedItems = skippedItems;
        
        // Append additional info to configuration if provided
        if (!string.IsNullOrEmpty(additionalInfo))
        {
            _activity.Configuration = string.IsNullOrEmpty(_activity.Configuration)
                ? additionalInfo
                : $"{_activity.Configuration} | {additionalInfo}";
        }

        await _activityLog.LogAsync(_activity);
    }

    /// <summary>
    /// Complete activity with failure status.
    /// </summary>
    public async Task FailAsync(Exception ex, int totalItems = 0, int processedItems = 0)
    {
        _completed = true;
        _activity.CompletedAt = DateTime.UtcNow;
        _activity.DurationSeconds = (_activity.CompletedAt.Value - _startTime).TotalSeconds;
        _activity.Status = ActivityStatus.Failed;
        _activity.TotalItems = totalItems;
        _activity.ProcessedItems = processedItems;
        _activity.FailedItems = totalItems - processedItems;
        _activity.ErrorMessage = ex.Message;
        _activity.ErrorDetails = ex.ToString();

        await _activityLog.LogAsync(_activity);
    }

    public async ValueTask DisposeAsync()
    {
        // Auto-complete if not already done (shouldn't happen in normal flow)
        if (!_completed)
        {
            _activity.CompletedAt = DateTime.UtcNow;
            _activity.DurationSeconds = (_activity.CompletedAt.Value - _startTime).TotalSeconds;
            _activity.Status = ActivityStatus.Cancelled;
            await _activityLog.LogAsync(_activity);
        }
    }
}
