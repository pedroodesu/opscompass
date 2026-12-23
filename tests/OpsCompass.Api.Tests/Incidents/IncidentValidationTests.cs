using System.Net;
using System.Net.Http.Headers;
using OpsCompass.Api.Tests.Auth;

namespace OpsCompass.Api.Tests.Incidents;

/// <summary>Incident endpoint tests that need no database: authentication and input validation.</summary>
public class IncidentValidationTests
{
    [Fact]
    public async Task Incidents_WithoutToken_ReturnUnauthorized()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var list = await client.GetAsync("/incidents");
        using var get = await client.GetAsync("/incidents/1");
        using var create = await client.PostAsJsonAsync("/incidents", new { title = "abc", description = "x", impact = "HIGH", urgency = "HIGH" });

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Theory]
    [InlineData("ab", "Something broke", "HIGH", "HIGH")]
    [InlineData("A valid title", "   ", "HIGH", "HIGH")]
    [InlineData("A valid title", "Something broke", "EXTREME", "HIGH")]
    [InlineData("A valid title", "Something broke", "HIGH", null)]
    [InlineData(null, null, null, null)]
    public async Task Create_WithInvalidValues_ReturnsBadRequest(string? title, string? description, string? impact, string? urgency)
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory);

        using var response = await client.PostAsJsonAsync("/incidents", new { title, description, impact, urgency });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_WithAVeryLongTitle_ReturnsBadRequest()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory);

        using var response = await client.PostAsJsonAsync(
            "/incidents",
            new { title = new string('t', 201), description = "Something broke", impact = "HIGH", urgency = "HIGH" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task List_WithAnUnknownStatus_ReturnsBadRequest()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory);

        using var response = await client.GetAsync("/incidents?status=BOGUS");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static HttpClient ClientWithToken(ApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenFactory.Create(TokenFactory.Analyst));
        return client;
    }
}
