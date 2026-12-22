using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;

namespace OpsCompass.Api.Tests.Database;

/// <summary>Starts one API on a migrated database with the demo users, shared by the read-only login tests.</summary>
public sealed class SeededApiFixture : IAsyncLifetime
{
    private TempDatabase? _database;

    public ApiFactory? Factory { get; private set; }

    public string ConnectionString =>
        _database?.ConnectionString ?? throw new InvalidOperationException("The test database was not created.");

    public Task InitializeAsync()
    {
        return TestDatabase.AdminConnectionString is null ? Task.CompletedTask : StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }

    private async Task StartAsync()
    {
        _database = await TempDatabase.CreateAsync();
        Factory = new ApiFactory(_database.ConnectionString, migrateOnStartup: true, seedDemoUsers: true);
        using var client = Factory.CreateClient(); // starting the app runs migrations and creates the demo users
        using var response = await client.GetAsync("/health/ready");
        response.EnsureSuccessStatusCode();
    }
}

public class LoginTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken, string TokenType, DateTimeOffset ExpiresAtUtc);

    public sealed record MeBody(string Id, string Username, string FullName, string[] Roles);

    [IntegrationTheory]
    [InlineData("requester.demo", "REQUESTER")]
    [InlineData("analyst.demo", "ANALYST")]
    [InlineData("approver.demo", "APPROVER")]
    [InlineData("auditor.demo", "AUDITOR")]
    [InlineData("admin.demo", "ADMINISTRATOR")]
    public async Task Login_WithDemoCredentials_ReturnsATokenThatIdentifiesTheUserAndRole(string username, string role)
    {
        using var client = fixture.Factory!.CreateClient();

        using var loginResponse = await Login(client, username, DemoPassword);
        var login = await loginResponse.Content.ReadFromJsonAsync<LoginBody>();

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        Assert.NotNull(login);
        Assert.Equal("Bearer", login.TokenType);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        using var meResponse = await client.GetAsync("/auth/me");
        var me = await meResponse.Content.ReadFromJsonAsync<MeBody>();

        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
        Assert.NotNull(me);
        Assert.Equal(username, me.Username);
        Assert.Equal(new[] { role }, me.Roles);
    }

    [IntegrationFact]
    public async Task Login_IgnoresCaseAndSurroundingSpacesInTheUsername()
    {
        using var client = fixture.Factory!.CreateClient();

        using var response = await Login(client, "  ANALYST.Demo ", DemoPassword);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Login_WithAWrongPassword_ReturnsUnauthorized()
    {
        using var client = fixture.Factory!.CreateClient();

        using var response = await Login(client, "analyst.demo", "wrong-password");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Login_WithAnUnknownUser_ReturnsTheSameAnswerAsAWrongPassword()
    {
        using var client = fixture.Factory!.CreateClient();

        using var unknownUser = await Login(client, "nobody.here", DemoPassword);
        using var wrongPassword = await Login(client, "analyst.demo", "wrong-password");
        var unknownProblem = await unknownUser.Content.ReadFromJsonAsync<ProblemDetails>();
        var wrongProblem = await wrongPassword.Content.ReadFromJsonAsync<ProblemDetails>();

        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.NotNull(unknownProblem);
        Assert.NotNull(wrongProblem);
        Assert.Equal(wrongProblem.Title, unknownProblem.Title);
        Assert.Equal(wrongProblem.Detail, unknownProblem.Detail);
    }

    [IntegrationFact]
    public async Task Login_WithAnInactiveUser_ReturnsUnauthorized()
    {
        await using var database = await TempDatabase.CreateAsync();
        await using var factory = new ApiFactory(database.ConnectionString, migrateOnStartup: true, seedDemoUsers: true);
        using var client = factory.CreateClient();
        await TestDatabase.ExecuteAsync(
            database.ConnectionString, "UPDATE users SET is_active = false WHERE username = 'analyst.demo'");

        using var response = await Login(client, "analyst.demo", DemoPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static Task<HttpResponseMessage> Login(HttpClient client, string username, string password)
    {
        return client.PostAsJsonAsync("/auth/login", new { username, password });
    }
}
