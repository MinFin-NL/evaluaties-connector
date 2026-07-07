using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace EvaluatiesConnector.Infrastructure.Postgres;

public class PostgresHealthCheck : IHealthCheck
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<PostgresHealthCheck> _logger;

    public PostgresHealthCheck(IConfiguration configuration, ILogger<PostgresHealthCheck> logger)
    {
        _configuration = configuration;
        _logger = logger;

        if (!PostgresDataSourceFactory.IsConfigured(configuration))
            throw new ArgumentNullException("Postgres:ConnectionString");
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // Lightweight configuration check only
            // Real service validation happens at application startup
            await Task.CompletedTask;

            return HealthCheckResult.Healthy("PostgreSQL is configured.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PostgreSQL health check failed");
            return HealthCheckResult.Unhealthy("PostgreSQL configuration error", ex);
        }
    }
}
