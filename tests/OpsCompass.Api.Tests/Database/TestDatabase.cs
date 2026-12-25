using Npgsql;

namespace OpsCompass.Api.Tests.Database;

/// <summary>
/// Helpers for tests that need a real PostgreSQL server. The server is given by the environment
/// variable OPSCOMPASS_TEST_CONNECTION (a connection string to the maintenance database, for a role
/// that can create databases). Each test creates its own temporary database and drops it afterwards.
/// </summary>
public static class TestDatabase
{
    public const string EnvironmentVariable = "OPSCOMPASS_TEST_CONNECTION";

    public static string? AdminConnectionString => Environment.GetEnvironmentVariable(EnvironmentVariable);

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<string> ScalarStringAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync()) ?? string.Empty;
    }

    public static async Task<long> ScalarLongAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}

/// <summary>A [Fact] that is skipped (with a clear reason) when no test database is configured.</summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.AdminConnectionString))
        {
            Skip = $"Set {TestDatabase.EnvironmentVariable} to run the PostgreSQL integration tests.";
        }
    }
}

/// <summary>A [Theory] that is skipped (with a clear reason) when no test database is configured.</summary>
public sealed class IntegrationTheoryAttribute : TheoryAttribute
{
    public IntegrationTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.AdminConnectionString))
        {
            Skip = $"Set {TestDatabase.EnvironmentVariable} to run the PostgreSQL integration tests.";
        }
    }
}

/// <summary>A brand new, empty database that is dropped when disposed.</summary>
public sealed class TempDatabase : IAsyncDisposable
{
    private readonly string _adminConnectionString;

    private TempDatabase(string adminConnectionString, string name, string connectionString)
    {
        _adminConnectionString = adminConnectionString;
        Name = name;
        ConnectionString = connectionString;
    }

    public string Name { get; }

    public string ConnectionString { get; }

    public static async Task<TempDatabase> CreateAsync()
    {
        var admin = TestDatabase.AdminConnectionString
            ?? throw new InvalidOperationException($"{TestDatabase.EnvironmentVariable} is not set.");

        var name = $"opscompass_test_{Guid.NewGuid():N}";
        await TestDatabase.ExecuteAsync(admin, $"CREATE DATABASE \"{name}\"");

        var connectionString = new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
        return new TempDatabase(admin, name, connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await TestDatabase.ExecuteAsync(_adminConnectionString, $"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)");
    }
}
