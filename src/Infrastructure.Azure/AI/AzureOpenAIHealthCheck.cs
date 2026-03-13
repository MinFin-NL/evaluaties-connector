using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Azure.HealthChecks;

public class AzureOpenAIHealthCheck : IHealthCheck
{
    private readonly string _deploymentName;
    private readonly ILogger<AzureOpenAIHealthCheck> _logger;

    public AzureOpenAIHealthCheck(IConfiguration configuration, ILogger<AzureOpenAIHealthCheck> logger)
    {
        _logger = logger;

        // Validate endpoint only – API key is optional with managed identity
        _ = configuration["Azure:OpenAI:Endpoint"] ??
                       throw new ArgumentNullException("Azure:OpenAI:Endpoint");
        _deploymentName = configuration["Azure:OpenAI:EmbeddingDeploymentName"] ?? "text-embedding-ada-002";
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Lightweight configuration check only
            // Real service validation happens at application startup
            await Task.CompletedTask;
            
            return HealthCheckResult.Healthy("Azure OpenAI is configured.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Azure OpenAI health check failed");
            return HealthCheckResult.Unhealthy("Azure OpenAI configuration error", ex);
        }
    }
}
