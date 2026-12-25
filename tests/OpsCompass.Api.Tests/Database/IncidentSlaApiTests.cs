using System.Net;
using System.Net.Http.Headers;

namespace OpsCompass.Api.Tests.Database;

public class IncidentSlaApiTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    public sealed record SlaBody(int ResponseTargetMinutes, string ResponseState, int ResolutionTargetMinutes, string ResolutionState);

    public sealed record SlaIncident(long Id, string Status, SlaBody Sla);

    [IntegrationFact]
    public async Task NewIncident_ShowsTheP1TargetsAndBothClocksOnTrack()
    {
        using var requester = await ClientAsync("requester.demo");

        var incident = await CreateAsync(requester, "HIGH", "HIGH");

        Assert.Equal(new SlaBody(15, "ON_TRACK", 240, "ON_TRACK"), incident.Sla);
    }

    [IntegrationFact]
    public async Task Targets_FollowThePriority()
    {
        using var requester = await ClientAsync("requester.demo");

        var low = await CreateAsync(requester, "LOW", "LOW"); // P4

        Assert.Equal(480, low.Sla.ResponseTargetMinutes);
        Assert.Equal(4320, low.Sla.ResolutionTargetMinutes);
    }

    [IntegrationFact]
    public async Task Clocks_FollowTheWorkOnTheIncident()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var incident = await CreateAsync(requester, "HIGH", "HIGH");

        var started = await ChangeAsync(analyst, incident.Id, "IN_PROGRESS");
        Assert.Equal("MET", started.Sla.ResponseState);
        Assert.Equal("ON_TRACK", started.Sla.ResolutionState);

        var pending = await ChangeAsync(analyst, incident.Id, "PENDING", reason: "Waiting for the user");
        Assert.Equal("PAUSED", pending.Sla.ResolutionState);

        var resumed = await ChangeAsync(analyst, incident.Id, "IN_PROGRESS");
        Assert.Equal("ON_TRACK", resumed.Sla.ResolutionState);

        var resolved = await ChangeAsync(analyst, incident.Id, "RESOLVED", resolution: "Done");
        Assert.Equal("MET", resolved.Sla.ResolutionState);
    }

    [IntegrationFact]
    public async Task ListFilter_FindsBreachedIncidents_AndNotTheOnesOnTrack()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var onTrack = await CreateAsync(requester, "HIGH", "HIGH");
        var oldId = await TestDatabase.ScalarLongAsync(
            fixture.ConnectionString,
            "INSERT INTO incidents (title, description, impact, urgency, requester_id, created_at) " +
            "SELECT 'Old incident ' || gen_random_uuid(), 'x', 1, 1, id, now() - interval '3 days' " +
            "FROM users WHERE username = 'requester.demo' RETURNING id");

        var breached = await analyst.GetFromJsonAsync<List<SlaIncident>>("/incidents?sla=BREACHED&limit=200");
        var onTrackList = await analyst.GetFromJsonAsync<List<SlaIncident>>("/incidents?sla=ON_TRACK&limit=200");

        Assert.NotNull(breached);
        Assert.Contains(breached, incident => incident.Id == oldId);
        Assert.DoesNotContain(breached, incident => incident.Id == onTrack.Id);
        Assert.NotNull(onTrackList);
        Assert.Contains(onTrackList, incident => incident.Id == onTrack.Id);
        Assert.DoesNotContain(onTrackList, incident => incident.Id == oldId);
    }

    private static async Task<SlaIncident> CreateAsync(HttpClient client, string impact, string urgency)
    {
        using var response = await client.PostAsJsonAsync(
            "/incidents",
            new { title = $"SLA {Guid.NewGuid():N}", description = "Created by an automated test.", impact, urgency });
        response.EnsureSuccessStatusCode();
        var incident = await response.Content.ReadFromJsonAsync<SlaIncident>();
        Assert.NotNull(incident);
        return incident;
    }

    private static async Task<SlaIncident> ChangeAsync(
        HttpClient client, long id, string toStatus, string? reason = null, string? resolution = null)
    {
        using var response = await client.PostAsJsonAsync($"/incidents/{id}/transitions", new { toStatus, reason, resolution });
        response.EnsureSuccessStatusCode();
        var incident = await response.Content.ReadFromJsonAsync<SlaIncident>();
        Assert.NotNull(incident);
        return incident;
    }

    private async Task<HttpClient> ClientAsync(string username)
    {
        var client = fixture.Factory!.CreateClient();
        using var response = await client.PostAsJsonAsync("/auth/login", new { username, password = DemoPassword });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginBody>();
        Assert.NotNull(login);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }
}
