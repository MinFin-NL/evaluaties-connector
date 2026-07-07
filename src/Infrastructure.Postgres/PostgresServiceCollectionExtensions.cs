using Microsoft.Extensions.DependencyInjection;

namespace EvaluatiesConnector.Infrastructure.Postgres;

public static class PostgresServiceCollectionExtensions
{
    /// <summary>
    ///     Registers the PostgreSQL health check (readiness of the search database).
    /// </summary>
    public static IServiceCollection AddPostgresMonitoring(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<PostgresHealthCheck>("postgres", tags: new[] { "ready", "postgres" });

        return services;
    }
}
