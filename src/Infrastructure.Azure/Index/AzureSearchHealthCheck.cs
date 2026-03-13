using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.HealthChecks;

public class AzureSearchHealthCheck : IHealthCheck
{
    private readonly ILogger<AzureSearchHealthCheck> _logger;

    public AzureSearchHealthCheck(IConfiguration configuration, ILogger<AzureSearchHealthCheck> logger)
    {
        _logger = logger;

        // Validate endpoint only – API key is optional with managed identity
        _ = configuration["Azure:Search:Endpoint"] ?? throw new ArgumentNullException("Azure:Search:Endpoint");
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Lightweight configuration check only
            // Real service validation happens at application startup
            await Task.CompletedTask;
            
            return HealthCheckResult.Healthy("Azure AI Search is configured.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Azure Search health check failed");
            return HealthCheckResult.Unhealthy("Azure Search configuration error", ex);
        }
    }
}