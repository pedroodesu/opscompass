using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace OpsCompass.Api.Database;

/// <summary>Readiness check: can the API open a connection and run a trivial query?</summary>
public sealed class DatabaseHealthCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return HealthCheckResult.Unhealthy("Connection string 'Default' is not configured.");
        }

        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(cancellationToken);

            return HealthCheckResult.Healthy();
        }
        catch (Exception exception)
        {
            // Any failure (network, authentication, timeout) means "not ready". The details stay in the logs.
            return HealthCheckResult.Unhealthy("Database is not reachable.", exception);
        }
    }
}
