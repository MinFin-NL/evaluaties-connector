using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.HealthChecks;

public class AzureDocumentIntelligenceHealthCheck : IHealthCheck
{
    private readonly ILogger<AzureDocumentIntelligenceHealthCheck> _logger;

    public AzureDocumentIntelligenceHealthCheck(IConfiguration configuration,
        ILogger<AzureDocumentIntelligenceHealthCheck> logger)
    {
        _logger = logger;

        // Validate endpoint only – API key is optional with managed identity
        _ = configuration["Azure:DocumentIntelligence:Endpoint"] ??
                       throw new ArgumentNullException("Azure:DocumentIntelligence:Endpoint");
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Lightweight configuration check only
            // Real service validation happens at application startup
            await Task.CompletedTask;
            
            return HealthCheckResult.Healthy("Azure Document Intelligence is configured.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Azure Document Intelligence health check failed");
            return HealthCheckResult.Unhealthy("Azure Document Intelligence configuration error", ex);
        }
    }
}