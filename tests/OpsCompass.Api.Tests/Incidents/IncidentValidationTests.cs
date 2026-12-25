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

    [Fact]
    public async Task List_WithAnUnknownSlaState_ReturnsBadRequest()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory);

        using var response = await client.GetAsync("/incidents?sla=BOGUS");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Assign_AndTransitions_WithoutToken_ReturnUnauthorized()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var assign = await client.PostAsJsonAsync("/incidents/1/assign", new { assigneeUsername = "analyst.demo" });
        using var transition = await client.PostAsJsonAsync("/incidents/1/transitions", new { toStatus = "IN_PROGRESS" });

        Assert.Equal(HttpStatusCode.Unauthorized, assign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, transition.StatusCode);
    }

    [Fact]
    public async Task Assign_AsARequester_ReturnsForbiddenBeforeTouchingTheDatabase()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory, TokenFactory.Requester);

        using var response = await client.PostAsJsonAsync("/incidents/1/assign", new { assigneeUsername = "analyst.demo" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("BOGUS", null, null)]
    [InlineData(null, null, null)]
    [InlineData("PENDING", null, null)]
    [InlineData("PENDING", "   ", null)]
    [InlineData("REOPENED", null, null)]
    [InlineData("RESOLVED", null, null)]
    [InlineData("RESOLVED", null, "   ")]
    public async Task Transition_WithMissingOrInvalidFields_ReturnsBadRequest(string? toStatus, string? reason, string? resolution)
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory);

        using var response = await client.PostAsJsonAsync("/incidents/1/transitions", new { toStatus, reason, resolution });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Assign_WithoutAnAssigneeUsername_ReturnsBadRequest()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory);

        using var response = await client.PostAsJsonAsync("/incidents/1/assign", new { assigneeUsername = "  " });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static HttpClient ClientWithToken(ApiFactory factory)
    {
        return ClientWithToken(factory, TokenFactory.Analyst);
    }

    private static HttpClient ClientWithToken(ApiFactory factory, OpsCompass.Api.Security.AuthenticatedUser user)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenFactory.Create(user));
        return client;
    }
}
