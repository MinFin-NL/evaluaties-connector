using EvaluatiesConnector.Infrastructure.Azure.Extensions;
using EvaluatiesConnector.Infrastructure.Postgres;
using EvaluatiesConnector.Presentation.MCP.Middleware;
using EvaluatiesConnector.Application.Query.DiscoverEvaluaties;
using EvaluatiesConnector.Application.Query.SearchDocuments;

// Parse command line arguments
var cmdArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
var isHttpMode = !cmdArgs.Contains("--stdio"); // Default to HTTP mode unless --stdio is specified

// Build configuration
var config = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", false)
    .AddEnvironmentVariables()
    .Build();

// HTTP mode - Run as ASP.NET Core web server with MCP-over-SSE
if (isHttpMode)
{
    var builder = WebApplication.CreateBuilder(cmdArgs);

    // Override port for Azure (uses 8080 by default)
    builder.WebHost.ConfigureKestrel(options =>
    {
        var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
        options.ListenAnyIP(int.Parse(port));
    });

    // Add configuration and services
    builder.Services.AddSingleton(config);
    
    // Add Application Insights telemetry
    builder.Services.AddApplicationInsightsTelemetry(options =>
    {
        options.ConnectionString = config.GetConnectionString("ApplicationInsights") ?? 
                                   Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");
    });
    
    // Enhanced logging with Application Insights
    builder.Services.AddLogging(loggingBuilder =>
    {
        loggingBuilder.AddApplicationInsights();
    });
    
    // Register TelemetryClient for custom telemetry
    builder.Services.AddSingleton<Microsoft.ApplicationInsights.TelemetryClient>();
    
    // Create search service factory and register executors
    builder.Services.AddSingleton(sp =>
    {
        var conf = sp.GetRequiredService<IConfiguration>();
        var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
        return new EvaluatiesConnector.Application.Query.Common.Factories.SearchServiceFactory(conf, loggerFactory);
    });
    
    builder.Services.AddSingleton(sp => sp.GetRequiredService<EvaluatiesConnector.Application.Query.Common.Factories.SearchServiceFactory>().CreateSearchExecutor());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<EvaluatiesConnector.Application.Query.Common.Factories.SearchServiceFactory>().CreateDiscoverExecutor());

    // Explicitly declare MCP server Azure service dependencies
    // (search itself now runs on PostgreSQL, validated separately below)
    var requiredServices = new[]
    {
        EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator.AzureService.OpenAI
    };

    // Add MCP server with HTTP transport (official SDK - SSE)
    builder.Services
        .AddMcpServer()
        .WithHttpTransport()
        .WithTools<SearchDocumentsMcpTool>()
        .WithTools<DiscoverEvaluatiesMcpTool>();

    // Add monitoring services (includes health checks) for declared services
    builder.Services.AddMonitoring(config, requiredServices);
    builder.Services.AddPostgresMonitoring();

    // Add CORS for cross-origin access
    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy =>
        {
            policy.AllowAnyOrigin()
                .AllowAnyMethod()
                .AllowAnyHeader();
        });
    });

    var app = builder.Build();

    // Validate Azure services at startup (using same service list)
    var validator = new EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator(
        config, 
        app.Services.GetRequiredService<ILogger<EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator>>(),
        app.Services.GetRequiredService<ILoggerFactory>());
    
    try
    {
        await validator.ValidateServicesAsync(requiredServices);
        await PostgresStartupValidator.ValidateAsync(config, app.Services.GetRequiredService<ILoggerFactory>());
    }
    catch (Exception ex)
    {
        var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
        startupLogger.LogCritical(ex, "Failed to validate backing services. Application cannot start.");
        return;
    }

    // Configure middleware pipeline
    app.UseCors();
    
    // Add API key authentication middleware (before MCP endpoints)
    app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
    
    app.MapHealthChecks("/health");
    app.MapHealthChecks("/health/ready");
    app.MapHealthChecks("/health/live");

    // Map MCP endpoints (official SDK handles SSE automatically)
    app.MapMcp("/mcp");

    var logger = app.Services.GetRequiredService<ILogger<Program>>();
    var authEnabled = config.GetValue<bool>("Authentication:Mcp:Enabled", false);
    var apiKey = config["Authentication:Mcp:ApiKey"];
    var apiKeyConfigured = !string.IsNullOrEmpty(apiKey);
    var authStatus = authEnabled && apiKeyConfigured ? "ENABLED" : "DISABLED (dev mode)";
    var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
    logger.LogInformation("BeleidsEvaluaties MCP Server started in HTTP/SSE mode");
    logger.LogInformation("Listening on port {Port}", port);
    logger.LogInformation("API Key Authentication: {Status}", authStatus);
    if (authEnabled && !apiKeyConfigured)
    {
        logger.LogWarning("Authentication is enabled but API key is not configured!");
    }
    logger.LogInformation("Available endpoints: POST /mcp, GET /health, GET /health/ready, GET /health/live");
    logger.LogInformation("MCP Tools registered: SearchDocumentsMcpTool, DiscoverEvaluatiesMcpTool");

    await app.RunAsync();
}
// stdio mode - Run as MCP server using official SDK
else
{
    var builder = Host.CreateApplicationBuilder(cmdArgs);

    // Configure logging to stderr (stdout is used for MCP protocol)
    builder.Logging.AddConsole(consoleLogOptions =>
    {
        consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Trace;
    });

    // Add configuration and services
    builder.Configuration.AddConfiguration(config);
    builder.Services.AddSingleton(config);
    
    // Create search service factory and register executors
    builder.Services.AddSingleton(sp =>
    {
        var conf = sp.GetRequiredService<IConfiguration>();
        var loggerFactory = sp.GetRequiredService<ILoggerFactory>();
        return new EvaluatiesConnector.Application.Query.Common.Factories.SearchServiceFactory(conf, loggerFactory);
    });
    
    builder.Services.AddSingleton(sp => sp.GetRequiredService<EvaluatiesConnector.Application.Query.Common.Factories.SearchServiceFactory>().CreateSearchExecutor());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<EvaluatiesConnector.Application.Query.Common.Factories.SearchServiceFactory>().CreateDiscoverExecutor());

    // Add MCP server with stdio transport
    builder.Services
        .AddMcpServer()
        .WithStdioServerTransport()
        .WithTools<SearchDocumentsMcpTool>()
        .WithTools<DiscoverEvaluatiesMcpTool>();

    var host = builder.Build();

    // Validate Azure services at startup
    var validator = new EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator(
        config,
        host.Services.GetRequiredService<ILogger<EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator>>(),
        host.Services.GetRequiredService<ILoggerFactory>());

    try
    {
        await validator.ValidateServicesAsync(new[]
        {
            EvaluatiesConnector.Infrastructure.Azure.Services.StartupHealthValidator.AzureService.OpenAI
        });
        await PostgresStartupValidator.ValidateAsync(config, host.Services.GetRequiredService<ILoggerFactory>());
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Failed to validate backing services: {ex.Message}");
        Environment.Exit(1);
    }

    await host.RunAsync();
}