using System.Net;
using System.Net.Http.Headers;

namespace OpsCompass.Api.Tests.Database;

public class AuditApiTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    public sealed record AuditEntryBody(long Id, string ActorUsername, string Action, Guid? ActorId, string? Reason);

    [IntegrationFact]
    public async Task SuccessfulLogin_IsAuditedWithTheActor()
    {
        using var client = fixture.Factory!.CreateClient();

        await LoginAsync(client, "approver.demo", DemoPassword);

        var events = await CountAsync(
            "actor_username = 'approver.demo' AND action = 'LOGIN_SUCCEEDED' AND actor_id IS NOT NULL AND entity_type = 'user'");
        Assert.True(events >= 1, "No LOGIN_SUCCEEDED event was recorded for approver.demo.");
    }

    [IntegrationFact]
    public async Task FailedLogin_OfAnUnknownUser_IsAuditedWithoutAnActor()
    {
        using var client = fixture.Factory!.CreateClient();
        var ghost = $"ghost.{Guid.NewGuid():N}";

        using var response = await client.PostAsJsonAsync("/auth/login", new { username = ghost, password = "whatever" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(
            1L,
            await CountAsync($"actor_username = '{ghost}' AND action = 'LOGIN_FAILED' AND reason = 'unknown_user' AND actor_id IS NULL"));
    }

    [IntegrationFact]
    public async Task FailedLogin_WithAWrongPassword_IsAuditedWithTheReason()
    {
        using var client = fixture.Factory!.CreateClient();

        using var response = await client.PostAsJsonAsync("/auth/login", new { username = "requester.demo", password = "wrong-password" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var events = await CountAsync("actor_username = 'requester.demo' AND action = 'LOGIN_FAILED' AND reason = 'wrong_password'");
        Assert.True(events >= 1, "No LOGIN_FAILED event with reason wrong_password was recorded.");
    }

    [IntegrationFact]
    public async Task FailedLogin_OfAnInactiveUser_IsAuditedWithTheReason()
    {
        await using var database = await TempDatabase.CreateAsync();
        await using var factory = new ApiFactory(database.ConnectionString, migrateOnStartup: true, seedDemoUsers: true);
        using var client = factory.CreateClient();
        await TestDatabase.ExecuteAsync(
            database.ConnectionString, "UPDATE users SET is_active = false WHERE username = 'analyst.demo'");

        using var response = await client.PostAsJsonAsync("/auth/login", new { username = "analyst.demo", password = DemoPassword });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(
            1L,
            await TestDatabase.ScalarLongAsync(
                database.ConnectionString,
                "SELECT count(*) FROM audit_log WHERE actor_username = 'analyst.demo' AND action = 'LOGIN_FAILED' AND reason = 'inactive_user'"));
    }

    [IntegrationFact]
    public async Task Audit_AsAnAuditor_ReturnsTheEventsNewestFirst()
    {
        using var client = fixture.Factory!.CreateClient();
        await LoginAsync(client, "auditor.demo", DemoPassword);

        using var response = await client.GetAsync("/audit");
        var entries = await response.Content.ReadFromJsonAsync<List<AuditEntryBody>>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(entries);
        Assert.NotEmpty(entries);
        Assert.Contains(entries, entry => entry.ActorUsername == "auditor.demo" && entry.Action == "LOGIN_SUCCEEDED");
        Assert.Equal(entries.Select(entry => entry.Id).OrderByDescending(id => id), entries.Select(entry => entry.Id));
    }

    [IntegrationFact]
    public async Task Audit_AsAnAdministrator_ReturnsOk()
    {
        using var client = fixture.Factory!.CreateClient();
        await LoginAsync(client, "admin.demo", DemoPassword);

        using var response = await client.GetAsync("/audit");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Audit_AsARequester_ReturnsForbidden()
    {
        using var client = fixture.Factory!.CreateClient();
        await LoginAsync(client, "requester.demo", DemoPassword);

        using var response = await client.GetAsync("/audit");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Audit_WithALimit_ReturnsAtMostThatManyEvents()
    {
        using var client = fixture.Factory!.CreateClient();
        await LoginAsync(client, "auditor.demo", DemoPassword);

        using var response = await client.GetAsync("/audit?limit=1");
        var entries = await response.Content.ReadFromJsonAsync<List<AuditEntryBody>>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(entries);
        Assert.Single(entries);
    }

    private async Task<long> CountAsync(string condition)
    {
        return await TestDatabase.ScalarLongAsync(
            fixture.ConnectionString, $"SELECT count(*) FROM audit_log WHERE {condition}");
    }

    private static async Task LoginAsync(HttpClient client, string username, string password)
    {
        using var response = await client.PostAsJsonAsync("/auth/login", new { username, password });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginBody>();
        Assert.NotNull(login);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
    }
}
