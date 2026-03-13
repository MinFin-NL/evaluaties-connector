using EvaluatiesConnector.Infrastructure.Azure.HealthChecks;
using EvaluatiesConnector.Infrastructure.Azure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.Extensions;

public static class MonitoringServiceCollectionExtensions
{
    /// <summary>
    /// Adds monitoring services and health checks for explicitly specified Azure services.
    /// </summary>
    /// <param name="services">The service collection</param>
    /// <param name="configuration">Application configuration</param>
    /// <param name="servicesToMonitor">Explicitly specify which Azure services to monitor</param>
    public static IServiceCollection AddMonitoring(
        this IServiceCollection services, 
        IConfiguration configuration,
        params StartupHealthValidator.AzureService[] servicesToMonitor)
    {
        var healthChecks = services.AddHealthChecks();

        // Register health checks only for explicitly specified services
        foreach (var service in servicesToMonitor)
        {
            switch (service)
            {
                case StartupHealthValidator.AzureService.Search:
                    healthChecks.AddCheck<AzureSearchHealthCheck>("azure_search", 
                        tags: new[] { "ready", "azure" });
                    break;
                    
                case StartupHealthValidator.AzureService.OpenAI:
                    healthChecks.AddCheck<AzureOpenAIHealthCheck>("azure_openai", 
                        tags: new[] { "ready", "azure" });
                    break;
                    
                case StartupHealthValidator.AzureService.DocumentIntelligence:
                    healthChecks.AddCheck<AzureDocumentIntelligenceHealthCheck>("azure_document_intelligence", 
                        tags: new[] { "ready", "azure" });
                    break;
            }
        }

        // Add console logging with structured output
        services.AddLogging(builder =>
        {
            builder.AddSimpleConsole(options =>
            {
                options.IncludeScopes = true;
                options.TimestampFormat = "[yyyy-MM-dd HH:mm:ss] ";
            });
        });

        return services;
    }

    /// <summary>
    /// Adds advanced monitoring with custom failure statuses for explicitly specified Azure services.
    /// </summary>
    public static IServiceCollection AddAdvancedMonitoring(
        this IServiceCollection services, 
        IConfiguration configuration,
        params StartupHealthValidator.AzureService[] servicesToMonitor)
    {
        // Add console logging with structured output
        services.AddLogging(builder =>
        {
            builder.AddSimpleConsole(options =>
            {
                options.IncludeScopes = true;
                options.TimestampFormat = "[yyyy-MM-dd HH:mm:ss] ";
            });
        });

        var healthChecks = services.AddHealthChecks();

        // Register health checks with custom failure statuses for explicitly specified services
        foreach (var service in servicesToMonitor)
        {
            switch (service)
            {
                case StartupHealthValidator.AzureService.Search:
                    healthChecks.AddCheck<AzureSearchHealthCheck>("azure_search", 
                        failureStatus: HealthStatus.Unhealthy,
                        tags: new[] { "critical", "ready", "azure" });
                    break;
                    
                case StartupHealthValidator.AzureService.OpenAI:
                    healthChecks.AddCheck<AzureOpenAIHealthCheck>("azure_openai",
                        failureStatus: HealthStatus.Unhealthy,
                        tags: new[] { "critical", "ready", "azure" });
                    break;
                    
                case StartupHealthValidator.AzureService.DocumentIntelligence:
                    healthChecks.AddCheck<AzureDocumentIntelligenceHealthCheck>("azure_document_intelligence",
                        failureStatus: HealthStatus.Degraded,
                        tags: new[] { "optional", "ready", "azure" });
                    break;
            }
        }

        return services;
    }
}