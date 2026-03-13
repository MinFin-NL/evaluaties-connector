using EvaluatiesConnector.Domain.Models;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;

namespace EvaluatiesConnector.Presentation.AdminPortal.Services;

/// <summary>
/// Service for monitoring pipeline activities with pagination support
/// </summary>
public class ActivityMonitorService
{
    private readonly PipelineServiceFactory _serviceFactory;
    private readonly ILogger<ActivityMonitorService> _logger;

    public ActivityMonitorService(
        PipelineServiceFactory serviceFactory,
        ILogger<ActivityMonitorService> logger)
    {
        _serviceFactory = serviceFactory;
        _logger = logger;
    }

    public async Task<ActivityMonitorResult> GetActivitiesAsync(
        int page = 1,
        int pageSize = 20,
        string? stageFilter = null,
        CancellationToken ct = default)
    {
        try
        {
            var activityLogService = _serviceFactory.CreateActivityLogService();
            
            // Get all recent activities (query last 3 months to ensure we have enough data)
            var activities = new List<PipelineActivity>();
            var currentMonth = DateTime.UtcNow;
            
            var stages = string.IsNullOrWhiteSpace(stageFilter)
                ? new[] { 
                    PipelineStage.Discovery, 
                    PipelineStage.Ingestion, 
                    PipelineStage.Extraction, 
                    PipelineStage.Generation, 
                    PipelineStage.Indexing 
                }
                : new[] { stageFilter };

            // Query last 3 months - each partition exactly once to avoid duplicates
            for (int monthOffset = 0; monthOffset < 3; monthOffset++)
            {
                var month = currentMonth.AddMonths(-monthOffset);
                var monthStart = new DateTime(month.Year, month.Month, 1);
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);
                
                foreach (var stage in stages)
                {
                    var monthActivities = await activityLogService.QueryActivitiesAsync(
                        stage,
                        monthStart,
                        monthEnd,
                        ct);
                    
                    activities.AddRange(monthActivities);
                }
            }

            // Sort by most recent first
            var sortedActivities = activities
                .OrderByDescending(a => a.StartedAt)
                .ToList();

            var totalCount = sortedActivities.Count;
            
            // Apply pagination
            var pagedActivities = sortedActivities
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToList();

            return new ActivityMonitorResult
            {
                Activities = pagedActivities,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize,
                TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get activities for page {Page}", page);
            return new ActivityMonitorResult
            {
                Activities = new List<PipelineActivity>(),
                TotalCount = 0,
                Page = page,
                PageSize = pageSize,
                TotalPages = 0,
                ErrorMessage = ex.Message
            };
        }
    }
}

public class ActivityMonitorResult
{
    public List<PipelineActivity> Activities { get; set; } = new();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages { get; set; }
    public string? ErrorMessage { get; set; }
}
