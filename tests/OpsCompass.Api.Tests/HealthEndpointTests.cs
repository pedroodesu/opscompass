using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace OpsCompass.Api.Tests;

public class HealthEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Health_ReturnsOkAndHealthy()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET /health returned HTTP {(int)response.StatusCode}, expected 200.");
        Assert.Equal("Healthy", body);
    }

    [Fact]
    public async Task UnknownRoute_ReturnsNotFound()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/does-not-exist");

        Assert.True(
            response.StatusCode == HttpStatusCode.NotFound,
            $"GET /does-not-exist returned HTTP {(int)response.StatusCode}, expected 404.");
    }
}
