using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using NCrontab;

namespace EvaluatiesConnector.Presentation.AdminPortal.Services;

/// <summary>
/// Background service for scheduled pipeline execution using cron expressions.
/// Runs as a singleton to expose NextRunTime to UI components.
/// </summary>
public class CronSchedulerService : BackgroundService
{
    private readonly PipelineExecutionService _pipelineService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<CronSchedulerService> _logger;
    private readonly bool _enabled;
    private readonly CrontabSchedule? _schedule;
    private readonly PipelineOptions _scheduledOptions;
    
    private DateTime? _nextRunTime;
    private readonly object _lock = new();

    public CronSchedulerService(
        PipelineExecutionService pipelineService,
        IConfiguration configuration,
        ILogger<CronSchedulerService> logger)
    {
        _pipelineService = pipelineService;
        _configuration = configuration;
        _logger = logger;

        // Read configuration
        _enabled = configuration.GetValue<bool>("Scheduler:Enabled");
        var cronExpression = configuration["Scheduler:Cron"] ?? "0 2 * * 1";
        var parallelism = configuration.GetValue<int>("Scheduler:Parallelism", 3);
        var force = configuration.GetValue<bool>("Scheduler:Force", false);

        // Validate and parse cron expression
        try
        {
            _schedule = CrontabSchedule.Parse(cronExpression, new CrontabSchedule.ParseOptions 
            { 
                IncludingSeconds = false 
            });
            
            if (_enabled)
            {
                _nextRunTime = _schedule.GetNextOccurrence(DateTime.UtcNow);
                _logger.LogInformation("Scheduler initialized: Enabled={Enabled}, Cron={Cron}, Next run: {NextRun} UTC", 
                    _enabled, cronExpression, _nextRunTime);
            }
            else
            {
                _logger.LogInformation("Scheduler initialized: Enabled={Enabled}, Cron={Cron}", 
                    _enabled, cronExpression);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse cron expression '{Cron}'. Scheduler disabled.", cronExpression);
            _enabled = false;
        }

        // Configure pipeline options for scheduled runs
        _scheduledOptions = new PipelineOptions
        {
            GoldenOnly = false,
            Parallelism = parallelism,
            Force = force,
            TriggeredBy = "Scheduled"
        };
    }

    /// <summary>
    /// Gets the next scheduled run time (UTC), or null if scheduler is disabled.
    /// </summary>
    public DateTime? NextRunTime
    {
        get
        {
            lock (_lock)
            {
                return _nextRunTime;
            }
        }
    }

    /// <summary>
    /// Gets whether the scheduler is enabled.
    /// </summary>
    public bool IsEnabled => _enabled;

    /// <summary>
    /// Gets the cron expression used by the scheduler.
    /// </summary>
    public string CronExpression => _configuration["Scheduler:Cron"] ?? "0 2 * * 1";

    /// <summary>
    /// Gets the pipeline options that will be used for scheduled runs.
    /// </summary>
    public PipelineOptions ScheduledOptions => _scheduledOptions;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled || _schedule == null)
        {
            _logger.LogInformation("Scheduler is disabled. Background service will not start.");
            return;
        }

        _logger.LogInformation("Scheduler background service started. Checking every minute for scheduled runs.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow;
                var nextRun = NextRunTime;

                if (nextRun.HasValue && now >= nextRun.Value)
                {
                    _logger.LogInformation("Scheduled pipeline execution triggered at {Now} UTC", now);

                    try
                    {
                        await _pipelineService.StartFullPipelineAsync(_scheduledOptions);
                    }
                    catch (InvalidOperationException ex) when (ex.Message.Contains("already running"))
                    {
                        _logger.LogWarning("Skipped scheduled run - pipeline already executing");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Scheduled pipeline execution failed");
                    }

                    // Calculate next run time
                    lock (_lock)
                    {
                        _nextRunTime = _schedule.GetNextOccurrence(DateTime.UtcNow);
                    }
                    
                    _logger.LogInformation("Next scheduled run: {NextRun} UTC", _nextRunTime);
                }

                // Wait 1 minute before next check
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // Expected when service is stopping
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in scheduler background service");
                await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            }
        }

        _logger.LogInformation("Scheduler background service stopped.");
    }
}
