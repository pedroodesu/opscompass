using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace OpsCompass.Api.Tests.Database;

public class IncidentApiTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    public sealed record UserBody(Guid Id, string Username);

    public sealed record IncidentBody(
        long Id,
        string Number,
        string Title,
        string Impact,
        string Urgency,
        string Priority,
        string Status,
        UserBody Requester,
        UserBody? Assignee);

    [IntegrationFact]
    public async Task Create_AsARequester_ReturnsTheIncidentWithPriorityAndRecordsAnAuditEvent()
    {
        using var client = await ClientAsync("requester.demo");

        using var response = await client.PostAsJsonAsync("/incidents", NewIncident(Unique("Printer on fire"), "HIGH", "LOW"));
        var incident = await response.Content.ReadFromJsonAsync<IncidentBody>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(incident);
        Assert.Equal($"/incidents/{incident.Id}", response.Headers.Location?.ToString());
        Assert.Matches(new Regex(@"^INC-\d{6}$"), incident.Number);
        Assert.Equal("P3", incident.Priority); // HIGH impact + LOW urgency
        Assert.Equal("NEW", incident.Status);
        Assert.Equal("requester.demo", incident.Requester.Username);
        Assert.Null(incident.Assignee);

        var events = await TestDatabase.ScalarLongAsync(
            fixture.ConnectionString,
            "SELECT count(*) FROM audit_log WHERE action = 'INCIDENT_CREATED' AND entity_type = 'incident' " +
            $"AND entity_id = '{incident.Id}' AND actor_username = 'requester.demo' AND actor_id IS NOT NULL");
        Assert.Equal(1L, events);
    }

    [IntegrationTheory]
    [InlineData("HIGH", "HIGH", "P1")]
    [InlineData("MEDIUM", "MEDIUM", "P3")]
    [InlineData("LOW", "LOW", "P4")]
    public async Task Create_CalculatesThePriorityFromImpactAndUrgency(string impact, string urgency, string expected)
    {
        using var client = await ClientAsync("requester.demo");

        using var response = await client.PostAsJsonAsync("/incidents", NewIncident(Unique("Matrix"), impact, urgency));
        var incident = await response.Content.ReadFromJsonAsync<IncidentBody>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(incident);
        Assert.Equal(expected, incident.Priority);
    }

    [IntegrationFact]
    public async Task Get_OwnIncident_ReturnsIt()
    {
        using var client = await ClientAsync("requester.demo");
        var created = await CreateAsync(client, Unique("Own"));

        using var response = await client.GetAsync($"/incidents/{created.Id}");
        var incident = await response.Content.ReadFromJsonAsync<IncidentBody>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(incident);
        Assert.Equal(created.Id, incident.Id);
    }

    [IntegrationFact]
    public async Task Get_AnotherUsersIncident_AsARequesterRole_ReturnsNotFound()
    {
        using var owner = await ClientAsync("requester.demo");
        var created = await CreateAsync(owner, Unique("Private"));
        using var other = await ClientAsync("approver.demo");

        using var response = await other.GetAsync($"/incidents/{created.Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [IntegrationTheory]
    [InlineData("analyst.demo")]
    [InlineData("admin.demo")]
    [InlineData("auditor.demo")]
    public async Task Get_AnyIncident_AsAnalystAdministratorOrAuditor_ReturnsIt(string username)
    {
        using var owner = await ClientAsync("requester.demo");
        var created = await CreateAsync(owner, Unique("Visible"));
        using var viewer = await ClientAsync(username);

        using var response = await viewer.GetAsync($"/incidents/{created.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Get_AnIncidentThatDoesNotExist_ReturnsNotFound()
    {
        using var client = await ClientAsync("admin.demo");

        using var response = await client.GetAsync("/incidents/999999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [IntegrationFact]
    public async Task List_AsARequesterRole_ReturnsOnlyTheirOwnIncidents()
    {
        using var requester = await ClientAsync("requester.demo");
        using var approver = await ClientAsync("approver.demo");
        var mine = await CreateAsync(requester, Unique("Mine"));
        var theirs = await CreateAsync(approver, Unique("Theirs"));

        var list = await requester.GetFromJsonAsync<List<IncidentBody>>("/incidents?limit=200");

        Assert.NotNull(list);
        Assert.Contains(list, incident => incident.Id == mine.Id);
        Assert.DoesNotContain(list, incident => incident.Id == theirs.Id);
        Assert.All(list, incident => Assert.Equal("requester.demo", incident.Requester.Username));
    }

    [IntegrationFact]
    public async Task List_AsAnAnalyst_ReturnsTheIncidentsOfEveryone()
    {
        using var requester = await ClientAsync("requester.demo");
        using var approver = await ClientAsync("approver.demo");
        var first = await CreateAsync(requester, Unique("First"));
        var second = await CreateAsync(approver, Unique("Second"));
        using var analyst = await ClientAsync("analyst.demo");

        var list = await analyst.GetFromJsonAsync<List<IncidentBody>>("/incidents?limit=200");

        Assert.NotNull(list);
        Assert.Contains(list, incident => incident.Id == first.Id);
        Assert.Contains(list, incident => incident.Id == second.Id);
    }

    [IntegrationFact]
    public async Task List_WithAStatusFilter_ReturnsOnlyThatStatus()
    {
        using var client = await ClientAsync("analyst.demo");
        await CreateAsync(client, Unique("Filter"));

        var list = await client.GetFromJsonAsync<List<IncidentBody>>("/incidents?status=NEW&limit=200");
        var resolved = await client.GetFromJsonAsync<List<IncidentBody>>("/incidents?status=RESOLVED&limit=200");

        Assert.NotNull(list);
        Assert.NotEmpty(list);
        Assert.All(list, incident => Assert.Equal("NEW", incident.Status));
        Assert.NotNull(resolved);
        Assert.Empty(resolved);
    }

    [IntegrationFact]
    public async Task List_WithALimit_ReturnsAtMostThatMany_NewestFirst()
    {
        using var client = await ClientAsync("analyst.demo");
        await CreateAsync(client, Unique("Limit one"));
        await CreateAsync(client, Unique("Limit two"));

        var list = await client.GetFromJsonAsync<List<IncidentBody>>("/incidents?limit=2");

        Assert.NotNull(list);
        Assert.Equal(2, list.Count);
        Assert.True(list[0].Id > list[1].Id, "The list is not ordered with the newest incident first.");
    }

    private static string Unique(string title) => $"{title} {Guid.NewGuid():N}";

    private static object NewIncident(string title, string impact, string urgency) =>
        new { title, description = "Created by an automated test.", impact, urgency };

    private static async Task<IncidentBody> CreateAsync(HttpClient client, string title)
    {
        using var response = await client.PostAsJsonAsync("/incidents", NewIncident(title, "MEDIUM", "MEDIUM"));
        response.EnsureSuccessStatusCode();
        var incident = await response.Content.ReadFromJsonAsync<IncidentBody>();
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
