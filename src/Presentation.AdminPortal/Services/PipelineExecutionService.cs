using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Presentation.AdminPortal.Services.LogCapture;
using System.Text.RegularExpressions;

namespace EvaluatiesConnector.Presentation.AdminPortal.Services;

/// <summary>
/// Background service that manages pipeline execution with progress tracking and log capture.
/// Supports running full pipeline or individual stages. Survives page refreshes.
/// </summary>
public class PipelineExecutionService : IHostedService
{
    private readonly PipelineServiceFactory _factory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly InMemoryLoggerProvider _logProvider;
    private CancellationTokenSource? _cancellationTokenSource;
    private Task? _executionTask;

    // Execution state
    private PipelineExecutionState _state = PipelineExecutionState.Idle;
    private string _currentStage = "Idle";
    private int _currentStageNumber = 0;
    private int _totalStages = 5;
    private DateTime? _startTime;
    private DateTime? _endTime;
    private string? _errorMessage;
    
    // Progress tracking
    private int _discoveredCount = 0;
    private int _processedCount = 0;
    private int _totalCount = 0;

    public PipelineExecutionService(
        PipelineServiceFactory factory,
        ILoggerFactory loggerFactory,
        InMemoryLoggerProvider logProvider)
    {
        _factory = factory;
        _loggerFactory = loggerFactory;
        _logProvider = logProvider;
    }

    // Public properties for UI
    public PipelineExecutionState State => _state;
    public string CurrentStage => _currentStage;
    public int CurrentStageNumber => _currentStageNumber;
    public int TotalStages => _totalStages;
    public DateTime? StartTime => _startTime;
    public DateTime? EndTime => _endTime;
    public string? ErrorMessage => _errorMessage;
    public int DiscoveredCount => _discoveredCount;
    public int ProcessedCount => _processedCount;
    public int TotalCount => _totalCount;
    
    public TimeSpan? Duration => _startTime.HasValue 
        ? (_endTime ?? DateTime.Now) - _startTime.Value 
        : null;

    public string ProgressText
    {
        get
        {
            if (_state == PipelineExecutionState.Idle)
                return "Ready to start";
            
            if (_state == PipelineExecutionState.Running)
            {
                if (_totalCount > 0)
                    return $"{_currentStage}: {_processedCount}/{_totalCount}";
                return $"{_currentStage}...";
            }

            if (_state == PipelineExecutionState.Completed)
                return $"Completed in {Duration?.ToString(@"mm\:ss")}";

            if (_state == PipelineExecutionState.Failed)
                return $"Failed at {_currentStage}";

            return "Cancelled";
        }
    }

    /// <summary>
    /// Starts the full pipeline execution.
    /// </summary>
    public async Task StartFullPipelineAsync(PipelineOptions options)
    {
        if (_state == PipelineExecutionState.Running)
            throw new InvalidOperationException("Pipeline is already running");

        _logProvider.Clear();
        ResetState();
        _state = PipelineExecutionState.Running;
        _startTime = DateTime.Now;
        _totalStages = 5;

        _cancellationTokenSource = new CancellationTokenSource();
        _executionTask = Task.Run(async () =>
        {
            try
            {
                var runner = new PipelineRunner(_factory, _loggerFactory.CreateLogger<PipelineRunner>());
                var metrics = new Dictionary<string, object>();

                await RunStageAsync("Discovery", 1, () => 
                    runner.RunDiscoverAsync(options, metrics, _cancellationTokenSource.Token));
                
                await RunStageAsync("Ingestion", 2, () => 
                    runner.RunIngestAsync(options, metrics, _cancellationTokenSource.Token));
                
                await RunStageAsync("Extraction", 3, () => 
                    runner.RunExtractAsync(options, metrics, _cancellationTokenSource.Token));
                
                await RunStageAsync("Generation", 4, () => 
                    runner.RunGenerateAsync(options, metrics, _cancellationTokenSource.Token));
                
                await RunStageAsync("Synchronization", 5, () => 
                    runner.RunSyncAsync(options, metrics, _cancellationTokenSource.Token));

                _state = PipelineExecutionState.Completed;
                _endTime = DateTime.Now;
                _currentStage = "Completed";
            }
            catch (OperationCanceledException)
            {
                _state = PipelineExecutionState.Cancelled;
                _endTime = DateTime.Now;
                _currentStage = "Cancelled";
            }
            catch (Exception ex)
            {
                _state = PipelineExecutionState.Failed;
                _endTime = DateTime.Now;
                _errorMessage = ex.Message;
            }
        });

        await Task.CompletedTask;
    }

    /// <summary>
    /// Starts execution of selected pipeline stages.
    /// </summary>
    public async Task StartSelectedStagesAsync(List<string> stageIds, PipelineOptions options)
    {
        if (_state == PipelineExecutionState.Running)
            throw new InvalidOperationException("Pipeline is already running");

        _logProvider.Clear();
        ResetState();
        _state = PipelineExecutionState.Running;
        _startTime = DateTime.Now;
        _totalStages = stageIds.Count;

        _cancellationTokenSource = new CancellationTokenSource();
        _executionTask = Task.Run(async () =>
        {
            try
            {
                var runner = new PipelineRunner(_factory, _loggerFactory.CreateLogger<PipelineRunner>());
                var metrics = new Dictionary<string, object>();

                int stageNumber = 1;
                foreach (var stageId in stageIds)
                {
                    switch (stageId.ToLower())
                    {
                        case "discovery":
                            await RunStageAsync("Discovery", stageNumber++, () => 
                                runner.RunDiscoverAsync(options, metrics, _cancellationTokenSource.Token));
                            break;
                        case "ingestion":
                            await RunStageAsync("Ingestion", stageNumber++, () => 
                                runner.RunIngestAsync(options, metrics, _cancellationTokenSource.Token));
                            break;
                        case "extraction":
                            await RunStageAsync("Extraction", stageNumber++, () => 
                                runner.RunExtractAsync(options, metrics, _cancellationTokenSource.Token));
                            break;
                        case "generation":
                            await RunStageAsync("Generation", stageNumber++, () => 
                                runner.RunGenerateAsync(options, metrics, _cancellationTokenSource.Token));
                            break;
                        case "synchronization":
                            await RunStageAsync("Synchronization", stageNumber++, () => 
                                runner.RunSyncAsync(options, metrics, _cancellationTokenSource.Token));
                            break;
                    }
                }

                _state = PipelineExecutionState.Completed;
                _endTime = DateTime.Now;
                _currentStage = "Completed";
            }
            catch (OperationCanceledException)
            {
                _state = PipelineExecutionState.Cancelled;
                _endTime = DateTime.Now;
                _currentStage = "Cancelled";
            }
            catch (Exception ex)
            {
                _state = PipelineExecutionState.Failed;
                _endTime = DateTime.Now;
                _errorMessage = ex.Message;
            }
        });

        await Task.CompletedTask;
    }

    /// <summary>
    /// Starts a single pipeline stage.
    /// </summary>
    public async Task StartStageAsync(string stage, PipelineOptions options)
    {
        if (_state == PipelineExecutionState.Running)
            throw new InvalidOperationException("Pipeline is already running");

        _logProvider.Clear();
        ResetState();
        _state = PipelineExecutionState.Running;
        _startTime = DateTime.Now;
        _totalStages = 1;

        _cancellationTokenSource = new CancellationTokenSource();
        _executionTask = Task.Run(async () =>
        {
            try
            {
                var runner = new PipelineRunner(_factory, _loggerFactory.CreateLogger<PipelineRunner>());
                var metrics = new Dictionary<string, object>();

                switch (stage.ToLower())
                {
                    case "discovery":
                        await RunStageAsync("Discovery", 1, () => 
                            runner.RunDiscoverAsync(options, metrics, _cancellationTokenSource.Token));
                        break;
                    case "ingestion":
                        await RunStageAsync("Ingestion", 1, () => 
                            runner.RunIngestAsync(options, metrics, _cancellationTokenSource.Token));
                        break;
                    case "extraction":
                        await RunStageAsync("Extraction", 1, () => 
                            runner.RunExtractAsync(options, metrics, _cancellationTokenSource.Token));
                        break;
                    case "generation":
                        await RunStageAsync("Generation", 1, () => 
                            runner.RunGenerateAsync(options, metrics, _cancellationTokenSource.Token));
                        break;
                    case "synchronization":
                        await RunStageAsync("Synchronization", 1, () => 
                            runner.RunSyncAsync(options, metrics, _cancellationTokenSource.Token));
                        break;
                }

                _state = PipelineExecutionState.Completed;
                _endTime = DateTime.Now;
                _currentStage = "Completed";
            }
            catch (OperationCanceledException)
            {
                _state = PipelineExecutionState.Cancelled;
                _endTime = DateTime.Now;
                _currentStage = "Cancelled";
            }
            catch (Exception ex)
            {
                _state = PipelineExecutionState.Failed;
                _endTime = DateTime.Now;
                _errorMessage = ex.Message;
            }
        });

        await Task.CompletedTask;
    }

    /// <summary>
    /// Cancels the running pipeline.
    /// </summary>
    public void Cancel()
    {
        _cancellationTokenSource?.Cancel();
    }

    private async Task RunStageAsync(string stageName, int stageNumber, Func<Task> stageAction)
    {
        _currentStage = stageName;
        _currentStageNumber = stageNumber;
        _processedCount = 0;
        _totalCount = 0;

        await stageAction();

        // Parse last few logs for progress metrics
        ParseRecentLogsForProgress();
    }

    private void ParseRecentLogsForProgress()
    {
        var recentLogs = _logProvider.GetRecentLogs(50);
        
        foreach (var log in recentLogs)
        {
            // "Discovered 47 evaluaties"
            var discoveredMatch = Regex.Match(log.Message, @"Discovered (\d+) evaluaties");
            if (discoveredMatch.Success)
            {
                _discoveredCount = int.Parse(discoveredMatch.Groups[1].Value);
                _totalCount = _discoveredCount;
            }

            // "Processing document 12/47" or similar patterns
            var progressMatch = Regex.Match(log.Message, @"(\d+)/(\d+)");
            if (progressMatch.Success)
            {
                _processedCount = int.Parse(progressMatch.Groups[1].Value);
                _totalCount = int.Parse(progressMatch.Groups[2].Value);
            }

            // "Processed 12 documents"
            var processedMatch = Regex.Match(log.Message, @"Processed (\d+)");
            if (processedMatch.Success)
            {
                _processedCount = int.Parse(processedMatch.Groups[1].Value);
            }
        }
    }

    private void ResetState()
    {
        _currentStage = "Idle";
        _currentStageNumber = 0;
        _startTime = null;
        _endTime = null;
        _errorMessage = null;
        _discoveredCount = 0;
        _processedCount = 0;
        _totalCount = 0;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // IHostedService implementation - nothing to start automatically
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_cancellationTokenSource != null && !_cancellationTokenSource.IsCancellationRequested)
        {
            _cancellationTokenSource.Cancel();
        }

        if (_executionTask != null)
        {
            await _executionTask;
        }
    }
}

public enum PipelineExecutionState
{
    Idle,
    Running,
    Completed,
    Failed,
    Cancelled
}
