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

    public ApiFactory() : this(null, false)
    {
    }

    // Internal on purpose: xUnit class fixtures may only have ONE public constructor.
    internal ApiFactory(string? connectionString, bool migrateOnStartup)
    {
        _settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = connectionString ?? string.Empty,
            ["Database:MigrateOnStartup"] = migrateOnStartup ? "true" : "false",
        };
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(_settings));
    }
}
