using System.Net;
using System.Net.Http.Headers;

namespace OpsCompass.Api.Tests.Database;

public class IncidentWorkflowTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    public sealed record UserBody(Guid Id, string Username);

    public sealed record WorkflowIncident(
        long Id,
        string Status,
        UserBody? Assignee,
        string? Resolution,
        DateTime? ResolvedAtUtc,
        DateTime? ClosedAtUtc);

    public sealed record ProblemBody(string? Title, string? Detail);

    [IntegrationFact]
    public async Task Assign_AsAnAnalyst_SetsTheAssignee_KeepsTheStatus_AndRecordsAnAuditEvent()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var id = await CreateAsync(requester);

        using var response = await analyst.PostAsJsonAsync($"/incidents/{id}/assign", new { assigneeUsername = "admin.demo", reason = "Needs an administrator" });
        var incident = await response.Content.ReadFromJsonAsync<WorkflowIncident>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(incident);
        Assert.Equal("NEW", incident.Status);
        Assert.Equal("admin.demo", incident.Assignee?.Username);
        Assert.Equal(
            1L,
            await CountAsync(
                $"action = 'INCIDENT_ASSIGNED' AND entity_id = '{id}' AND actor_username = 'analyst.demo' AND reason = 'Needs an administrator'"));
    }

    [IntegrationTheory]
    [InlineData("requester.demo")]
    [InlineData("auditor.demo")]
    [InlineData("approver.demo")]
    public async Task Assign_AsAnyoneWhoDoesNotWorkOnIncidents_ReturnsForbidden(string username)
    {
        using var requester = await ClientAsync("requester.demo");
        using var client = await ClientAsync(username);
        var id = await CreateAsync(requester);

        using var response = await client.PostAsJsonAsync($"/incidents/{id}/assign", new { assigneeUsername = "analyst.demo" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [IntegrationTheory]
    [InlineData("requester.demo")]
    [InlineData("nobody.at.all")]
    public async Task Assign_ToSomeoneWhoCannotWorkOnIncidents_ReturnsBadRequest(string assignee)
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var id = await CreateAsync(requester);

        using var response = await analyst.PostAsJsonAsync($"/incidents/{id}/assign", new { assigneeUsername = assignee });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Assign_AnIncidentThatDoesNotExist_ReturnsNotFound()
    {
        using var analyst = await ClientAsync("analyst.demo");

        using var response = await analyst.PostAsJsonAsync("/incidents/999999999/assign", new { assigneeUsername = "analyst.demo" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [IntegrationFact]
    public async Task WholeLifecycle_ThroughTheApi_Works_AndEveryChangeIsAudited()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var id = await CreateAsync(requester);

        var started = await ChangeAsync(analyst, id, "IN_PROGRESS", HttpStatusCode.OK);
        Assert.Equal("analyst.demo", started?.Assignee?.Username); // the analyst who starts the work takes it
        await ChangeAsync(analyst, id, "PENDING", HttpStatusCode.OK, reason: "Waiting for the user");
        await ChangeAsync(analyst, id, "IN_PROGRESS", HttpStatusCode.OK);
        await ChangeAsync(analyst, id, "RESOLVED", HttpStatusCode.OK, resolution: "Replaced the toner");
        await ChangeAsync(requester, id, "REOPENED", HttpStatusCode.OK, reason: "Still broken");
        await ChangeAsync(analyst, id, "IN_PROGRESS", HttpStatusCode.OK);
        await ChangeAsync(analyst, id, "RESOLVED", HttpStatusCode.OK, resolution: "Replaced the drum");
        var closed = await ChangeAsync(requester, id, "CLOSED", HttpStatusCode.OK);

        Assert.NotNull(closed);
        Assert.Equal("CLOSED", closed.Status);
        Assert.Equal("Replaced the drum", closed.Resolution);
        Assert.NotNull(closed.ResolvedAtUtc);
        Assert.NotNull(closed.ClosedAtUtc);
        Assert.Equal(8L, await CountAsync($"action = 'INCIDENT_STATUS_CHANGED' AND entity_id = '{id}'"));
        Assert.Equal(
            1L,
            await CountAsync($"action = 'INCIDENT_STATUS_CHANGED' AND entity_id = '{id}' AND reason = 'Waiting for the user'"));
    }

    [IntegrationFact]
    public async Task Requester_CannotDoTheWorkOfAnAnalyst()
    {
        using var requester = await ClientAsync("requester.demo");
        var id = await CreateAsync(requester);

        await ChangeAsync(requester, id, "IN_PROGRESS", HttpStatusCode.Forbidden);
    }

    [IntegrationFact]
    public async Task Auditor_CanReadButNotChangeIncidents()
    {
        using var requester = await ClientAsync("requester.demo");
        using var auditor = await ClientAsync("auditor.demo");
        var id = await CreateAsync(requester);

        await ChangeAsync(auditor, id, "IN_PROGRESS", HttpStatusCode.Forbidden);
    }

    [IntegrationFact]
    public async Task SomeoneElsesIncident_CannotBeChangedByAnotherRequesterRole_AndLooksNonexistent()
    {
        using var requester = await ClientAsync("requester.demo");
        using var other = await ClientAsync("approver.demo");
        var id = await CreateAsync(requester);

        await ChangeAsync(other, id, "CLOSED", HttpStatusCode.NotFound);
    }

    [IntegrationFact]
    public async Task StatusChangeThatTheStateMachineRefuses_ReturnsConflict_AndChangesAndAuditsNothing()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var id = await CreateAsync(requester);

        var problem = await ChangeForProblemAsync(analyst, id, "RESOLVED", resolution: "Skipped the work");

        Assert.Contains("NEW -> RESOLVED", problem.Detail);
        var current = await analyst.GetFromJsonAsync<WorkflowIncident>($"/incidents/{id}");
        Assert.Equal("NEW", current?.Status);
        Assert.Equal(0L, await CountAsync($"action = 'INCIDENT_STATUS_CHANGED' AND entity_id = '{id}'"));
    }

    [IntegrationFact]
    public async Task ClosedIncident_CannotBeAssignedOrChangedAgain_ReturnsConflict()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var id = await CreateAsync(requester);
        await ChangeAsync(analyst, id, "IN_PROGRESS", HttpStatusCode.OK);
        await ChangeAsync(analyst, id, "RESOLVED", HttpStatusCode.OK, resolution: "Done");
        await ChangeAsync(requester, id, "CLOSED", HttpStatusCode.OK);

        var problem = await ChangeForProblemAsync(analyst, id, "IN_PROGRESS");
        using var assign = await analyst.PostAsJsonAsync($"/incidents/{id}/assign", new { assigneeUsername = "admin.demo" });

        Assert.Contains("closed", problem.Detail);
        Assert.Equal(HttpStatusCode.Conflict, assign.StatusCode);
    }

    private async Task<long> CountAsync(string condition)
    {
        return await TestDatabase.ScalarLongAsync(
            fixture.ConnectionString, $"SELECT count(*) FROM audit_log WHERE {condition}");
    }

    private static async Task<long> CreateAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/incidents",
            new { title = $"Workflow {Guid.NewGuid():N}", description = "Created by an automated test.", impact = "MEDIUM", urgency = "MEDIUM" });
        response.EnsureSuccessStatusCode();
        var incident = await response.Content.ReadFromJsonAsync<WorkflowIncident>();
        Assert.NotNull(incident);
        return incident.Id;
    }

    private static async Task<WorkflowIncident?> ChangeAsync(
        HttpClient client,
        long id,
        string toStatus,
        HttpStatusCode expected,
        string? reason = null,
        string? resolution = null)
    {
        using var response = await client.PostAsJsonAsync($"/incidents/{id}/transitions", new { toStatus, reason, resolution });

        Assert.Equal(expected, response.StatusCode);
        return expected == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<WorkflowIncident>() : null;
    }

    private static async Task<ProblemBody> ChangeForProblemAsync(
        HttpClient client, long id, string toStatus, string? resolution = null)
    {
        using var response = await client.PostAsJsonAsync($"/incidents/{id}/transitions", new { toStatus, resolution });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemBody>();
        Assert.NotNull(problem);
        return problem;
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
