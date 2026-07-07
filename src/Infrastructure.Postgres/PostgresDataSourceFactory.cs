using Microsoft.Extensions.Configuration;
using Npgsql;
using Pgvector.Npgsql;

namespace EvaluatiesConnector.Infrastructure.Postgres;

/// <summary>
///     Creates Npgsql data sources for the evaluaties database with the pgvector
///     type mappings enabled. Connection string comes from Postgres:ConnectionString
///     (environment variable: Postgres__ConnectionString).
/// </summary>
public static class PostgresDataSourceFactory
{
    public static bool IsConfigured(IConfiguration config)
    {
        return !string.IsNullOrWhiteSpace(config["Postgres:ConnectionString"]);
    }

    public static string GetConnectionString(IConfiguration config)
    {
        return config["Postgres:ConnectionString"]
               ?? throw new InvalidOperationException(
                   "PostgreSQL not configured. Please set Postgres:ConnectionString " +
                   "(environment variable Postgres__ConnectionString).");
    }

    public static NpgsqlDataSource Create(IConfiguration config)
    {
        var builder = new NpgsqlDataSourceBuilder(GetConnectionString(config));
        builder.UseVector();
        return builder.Build();
    }
}
