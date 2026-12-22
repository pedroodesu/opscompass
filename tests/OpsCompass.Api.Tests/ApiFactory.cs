using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace OpsCompass.Api.Tests;

/// <summary>
/// Starts the API in memory for tests. It uses the "Testing" environment so that machine-specific
/// settings (user-secrets, appsettings.Development.json) never leak into the tests, and it lets
/// each test choose the database connection string explicitly.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly Dictionary<string, string?> _settings;
    private readonly string _environment;

    public ApiFactory() : this(null, false)
    {
    }

    // Internal on purpose: xUnit class fixtures may only have ONE public constructor.
    internal ApiFactory(
        string? connectionString,
        bool migrateOnStartup,
        bool seedDemoUsers = false,
        string environment = "Testing",
        string jwtSigningKey = TestJwt.SigningKey)
    {
        _environment = environment;
        _settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = connectionString ?? string.Empty,
            ["Database:MigrateOnStartup"] = migrateOnStartup ? "true" : "false",
            ["Database:SeedDemoUsers"] = seedDemoUsers ? "true" : "false",
            ["Jwt:SigningKey"] = jwtSigningKey,
        };
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(_settings));
    }
}

/// <summary>JWT settings shared by the tests. This key is only for tests and protects nothing.</summary>
public static class TestJwt
{
    public const string SigningKey = "test-only-signing-key-0123456789-abcdefghijklmnop";
}
