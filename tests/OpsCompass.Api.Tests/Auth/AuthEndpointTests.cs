using System.Net;
using System.Net.Http.Headers;

namespace OpsCompass.Api.Tests.Auth;

public class AuthEndpointTests
{
    public sealed record MeBody(string Id, string Username, string FullName, string[] Roles);

    [Fact]
    public async Task Me_WithoutToken_ReturnsUnauthorized()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithGarbageToken_ReturnsUnauthorized()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory, "this.is.not-a-jwt");

        using var response = await client.GetAsync("/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithTokenSignedByAnotherKey_ReturnsUnauthorized()
    {
        await using var factory = new ApiFactory();
        var forged = TokenFactory.Create(
            TokenFactory.Analyst, signingKey: "another-signing-key-0123456789-abcdefghijklmnop");
        using var client = ClientWithToken(factory, forged);

        using var response = await client.GetAsync("/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithExpiredToken_ReturnsUnauthorized()
    {
        await using var factory = new ApiFactory();
        var expired = TokenFactory.Create(
            TokenFactory.Analyst, timeProvider: new FixedTimeProvider(DateTimeOffset.UtcNow.AddHours(-3)));
        using var client = ClientWithToken(factory, expired);

        using var response = await client.GetAsync("/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_WithAValidToken_ReturnsTheUserAndRoles()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory, TokenFactory.Create(TokenFactory.Analyst));

        using var response = await client.GetAsync("/auth/me");
        var body = await response.Content.ReadFromJsonAsync<MeBody>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(body);
        Assert.Equal("analyst.demo", body.Username);
        Assert.Equal(new[] { "ANALYST" }, body.Roles);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"username\":\"analyst.demo\"}")]
    [InlineData("{\"username\":\"   \",\"password\":\"x\"}")]
    public async Task Login_WithMissingFields_ReturnsBadRequest(string json)
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/auth/login", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Audit_WithoutToken_ReturnsUnauthorized()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/audit");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Audit_AsAnAnalyst_ReturnsForbidden()
    {
        await using var factory = new ApiFactory();
        using var client = ClientWithToken(factory, TokenFactory.Create(TokenFactory.Analyst));

        using var response = await client.GetAsync("/audit");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithImpossibleValues_ReturnsBadRequestWithoutTouchingTheDatabase()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        var payloads = new[]
        {
            new { username = "bad\u0000name", password = "x" },
            new { username = new string('a', 201), password = "x" },
            new { username = "analyst.demo", password = new string('p', 1025) },
        };

        foreach (var payload in payloads)
        {
            using var response = await client.PostAsJsonAsync("/auth/login", payload);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short")]
    public async Task Api_WithAMissingOrShortSigningKey_RefusesToWork(string signingKey)
    {
        await using var factory = new ApiFactory(
            connectionString: null, migrateOnStartup: false, jwtSigningKey: signingKey);

        // The check runs when the app starts (or at the latest on the first authenticated request).
        var exception = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var client = factory.CreateClient();
            await client.GetAsync("/auth/me");
        });

        Assert.Contains("Jwt:SigningKey", exception.ToString());
    }

    private static HttpClient ClientWithToken(ApiFactory factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
