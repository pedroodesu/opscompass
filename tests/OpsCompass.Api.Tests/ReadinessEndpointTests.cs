using System.Net;
using OpsCompass.Api.Tests.Database;

namespace OpsCompass.Api.Tests;

public class ReadinessEndpointTests
{
    // Port 1 refuses connections immediately, so no real database is needed to test the error paths.
    private const string UnreachableConnectionString =
        "Host=127.0.0.1;Port=1;Database=opscompass;Username=nobody;Password=nobody;Timeout=2";

    [Fact]
    public async Task Ready_WithoutConnectionString_ReturnsServiceUnavailable()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Ready_WithUnreachableDatabase_ReturnsServiceUnavailable()
    {
        await using var factory = new ApiFactory(UnreachableConnectionString, migrateOnStartup: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", body);
    }

    [Fact]
    public async Task Health_StaysOk_EvenWhenDatabaseIsUnreachable()
    {
        await using var factory = new ApiFactory(UnreachableConnectionString, migrateOnStartup: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Ready_WithDatabase_ReturnsOk()
    {
        await using var database = await TempDatabase.CreateAsync();
        await using var factory = new ApiFactory(database.ConnectionString, migrateOnStartup: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Startup_WithMigrationsEnabled_CreatesTheSchema()
    {
        await using var database = await TempDatabase.CreateAsync();
        await using var factory = new ApiFactory(database.ConnectionString, migrateOnStartup: true);
        using var client = factory.CreateClient(); // starting the app runs the migrations

        using var response = await client.GetAsync("/health/ready");
        var roles = await TestDatabase.ScalarLongAsync(database.ConnectionString, "SELECT count(*) FROM roles");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5L, roles);
    }
}
