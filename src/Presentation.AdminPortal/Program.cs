using EvaluatiesConnector.Presentation.AdminPortal.Components;
using MudBlazor.Services;
using EvaluatiesConnector.Application.Ingestion.src.Pipeline;
using EvaluatiesConnector.Application.Query.Common.Factories;
using EvaluatiesConnector.Application.Observability.DataInspection;
using EvaluatiesConnector.Common;
using EvaluatiesConnector.Presentation.AdminPortal.Services;
using EvaluatiesConnector.Presentation.AdminPortal.Services.LogCapture;
using EvaluatiesConnector.Infrastructure.Azure.Extensions;
using EvaluatiesConnector.Infrastructure.Postgres;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Add Application Insights telemetry
builder.Services.AddApplicationInsightsTelemetry(options =>
{
    options.ConnectionString = builder.Configuration.GetConnectionString("ApplicationInsights") ?? 
                               Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");
});

// Enhanced logging with Application Insights
builder.Services.AddLogging(loggingBuilder =>
{
    loggingBuilder.AddApplicationInsights();
});

// Register TelemetryClient for custom telemetry
builder.Services.AddSingleton<Microsoft.ApplicationInsights.TelemetryClient>();

// Add MudBlazor with dark theme configuration
builder.Services.AddMudServices(config =>
{
    config.SnackbarConfiguration.PositionClass = MudBlazor.Defaults.Classes.Position.BottomRight;
});

// Add authentication
builder.Services.AddScoped<EvaluatiesConnector.Presentation.AdminPortal.Services.AuthService>();

// Add logging capture
var logProvider = new InMemoryLoggerProvider(maxLogCount: 2000);
builder.Services.AddSingleton(logProvider);
builder.Logging.AddProvider(logProvider);

// Add pipeline services
builder.Services.AddSingleton<ISystemClock>(new SystemClock());
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
    var clock = sp.GetRequiredService<ISystemClock>();
    return new PipelineServiceFactory(config, loggerFactory, clock);
});

// Add pipeline execution service as hosted service
builder.Services.AddSingleton<PipelineExecutionService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PipelineExecutionService>());

// Add cron scheduler service (always registered as singleton for UI access)
builder.Services.AddSingleton<CronSchedulerService>();
// Only add as hosted service if enabled in configuration
if (builder.Configuration.GetValue<bool>("Scheduler:Enabled"))
{
    builder.Services.AddHostedService(sp => sp.GetRequiredService<CronSchedulerService>());
}

// Add infrastructure reset service
builder.Services.AddSingleton<InfrastructureResetService>();

// Add data inspection service
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
    return new DataInspectionService(config, loggerFactory);
});

// Add search services
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
    return new SearchServiceFactory(config, loggerFactory);
});
builder.Services.AddSingleton(sp => sp.GetRequiredService<SearchServiceFactory>().CreateSearchExecutor());
builder.Services.AddSingleton(sp => sp.GetRequiredService<SearchServiceFactory>().CreateDiscoverExecutor());

// Add HttpClient for MCP server (external container in Azure Container Apps)
builder.Services.AddHttpClient("McpClient", (sp, client) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var mcpUrl = config["McpServer:Url"];
    if (!string.IsNullOrEmpty(mcpUrl))
    {
        client.BaseAddress = new Uri(mcpUrl);
    }
});

// Add MCP server monitoring service
builder.Services.AddSingleton<McpServerService>();

// Add Activity Monitor service
builder.Services.AddScoped<ActivityMonitorService>();

// Explicitly declare AdminPortal Azure service dependencies
// (search itself now runs on PostgreSQL, validated separately below)
var requiredServices = new[]
{
    EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator.AzureService.OpenAI,
    EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator.AzureService.DocumentIntelligence
};

// Add monitoring services (includes health checks) for declared services
builder.Services.AddMonitoring(builder.Configuration, requiredServices);
builder.Services.AddPostgresMonitoring();

var app = builder.Build();

// Validate Azure services at startup (using same service list)
var validator = new EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator(
    app.Configuration,
    app.Services.GetRequiredService<ILogger<EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator>>(),
    app.Services.GetRequiredService<ILoggerFactory>());

try
{
    await validator.ValidateServicesAsync(requiredServices);
    await PostgresStartupValidator.ValidateAsync(
        app.Configuration, app.Services.GetRequiredService<ILoggerFactory>());
}
catch (Exception ex)
{
    var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
    startupLogger.LogWarning(ex, "Failed to validate backing services at startup. Some functionality may be limited.");
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

// Map health check endpoints
app.MapHealthChecks("/health");
app.MapHealthChecks("/health/ready");
app.MapHealthChecks("/health/live");

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

var logger = app.Services.GetRequiredService<ILogger<Program>>();
var mcpServerUrl = app.Configuration["McpServer:Url"];
logger.LogInformation("EvaluatiesConnector WebApp started");
logger.LogInformation("Blazor Admin UI available at: /");
logger.LogInformation("Health checks: /health, /health/ready, /health/live");
if (!string.IsNullOrEmpty(mcpServerUrl))
{
    logger.LogInformation("MCP Server URL: {McpServerUrl}", mcpServerUrl);
}
else
{
    logger.LogWarning("MCP Server URL not configured. MCP functionality will be unavailable.");
}

app.Run();
