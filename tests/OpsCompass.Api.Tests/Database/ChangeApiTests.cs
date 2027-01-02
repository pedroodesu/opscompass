using System.Net;
using System.Net.Http.Headers;

namespace OpsCompass.Api.Tests.Database;

public class ChangeApiTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    public sealed record ChangeBody(long Id, string Number, string Type, string Status, string? DecisionComment);

    public sealed record RiskBody(int Score, string Level);

    public sealed record AssessedBody(RiskBody Risk);

    [IntegrationFact]
    public async Task Create_StartsAsDraft_AndIsAudited()
    {
        using var requester = await ClientAsync("requester.demo");

        var change = await CreateAsync(requester);

        Assert.Equal("DRAFT", change.Status);
        Assert.Equal("NORMAL", change.Type);
        Assert.StartsWith("CHG-", change.Number);
        Assert.Equal(1L, await TestDatabase.ScalarLongAsync(
            fixture.ConnectionString,
            $"SELECT count(*) FROM audit_log WHERE action = 'CHANGE_CREATED' AND entity_id = '{change.Id}'"));
    }

    [IntegrationTheory]
    [InlineData("approver.demo")]
    [InlineData("auditor.demo")]
    public async Task Get_AsARoleThatSeesEverything_ReturnsTheChange(string username)
    {
        using var requester = await ClientAsync("requester.demo");
        using var client = await ClientAsync(username);
        var change = await CreateAsync(requester);

        using var response = await client.GetAsync($"/changes/{change.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Requester_CannotSeeSomeoneElsesChange()
    {
        using var analyst = await ClientAsync("analyst.demo");
        using var requester = await ClientAsync("requester.demo");
        var change = await CreateAsync(analyst);

        using var response = await requester.GetAsync($"/changes/{change.Id}");
        var list = await requester.GetFromJsonAsync<ChangeBody[]>("/changes?limit=200");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(list!, item => item.Id == change.Id);
    }

    [IntegrationFact]
    public async Task Create_AsAnAuditor_ReturnsForbidden()
    {
        using var auditor = await ClientAsync("auditor.demo");

        using var response = await auditor.PostAsJsonAsync(
            "/changes", new { title = "Not allowed", description = "Auditors only read", type = "NORMAL" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [IntegrationFact]
    public async Task InvalidInput_ReturnsBadRequest()
    {
        using var requester = await ClientAsync("requester.demo");

        using var create = await requester.PostAsJsonAsync("/changes", new { title = "x", description = "", type = "URGENT" });
        using var list = await requester.GetAsync("/changes?status=BOGUS");

        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, list.StatusCode);
    }

    [IntegrationFact]
    public async Task WithoutAToken_ReturnsUnauthorized()
    {
        using var client = fixture.Factory!.CreateClient();

        using var response = await client.GetAsync("/changes");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [IntegrationFact]
    public async Task AssessRisk_ReturnsTheScore_AndIsAudited()
    {
        using var requester = await ClientAsync("requester.demo");
        var change = await CreateAsync(requester);

        using var response = await requester.PutAsJsonAsync($"/changes/{change.Id}/risk", new { answers = Answers() });
        var assessed = await response.Content.ReadFromJsonAsync<AssessedBody>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(25, assessed!.Risk.Score);
        Assert.Equal("LOW", assessed.Risk.Level);
        Assert.Equal(1L, await TestDatabase.ScalarLongAsync(
            fixture.ConnectionString,
            $"SELECT count(*) FROM audit_log WHERE action = 'CHANGE_RISK_ASSESSED' AND entity_id = '{change.Id}'"));
    }

    [IntegrationTheory]
    [InlineData("auditor.demo", HttpStatusCode.Forbidden)]
    [InlineData("approver.demo", HttpStatusCode.Forbidden)]
    [InlineData("analyst.demo", HttpStatusCode.OK)]
    public async Task AssessRisk_DependsOnTheRole(string username, HttpStatusCode expected)
    {
        using var requester = await ClientAsync("requester.demo");
        using var client = await ClientAsync(username);
        var change = await CreateAsync(requester);

        using var response = await client.PutAsJsonAsync($"/changes/{change.Id}/risk", new { answers = Answers() });

        Assert.Equal(expected, response.StatusCode);
    }

    [IntegrationFact]
    public async Task AssessRisk_RejectsIncompleteAnswers_HidesOtherPeoplesChanges_AndRefusesAfterDraft()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        var own = await CreateAsync(requester);
        var other = await CreateAsync(analyst);

        using var incomplete = await requester.PutAsJsonAsync(
            $"/changes/{own.Id}/risk", new { answers = new Dictionary<string, bool> { ["DOWNTIME"] = true } });
        using var hidden = await requester.PutAsJsonAsync($"/changes/{other.Id}/risk", new { answers = Answers() });
        await TestDatabase.ExecuteAsync(
            fixture.ConnectionString, $"UPDATE change_requests SET status = 'CANCELLED' WHERE id = {own.Id}");
        using var late = await requester.PutAsJsonAsync($"/changes/{own.Id}/risk", new { answers = Answers() });

        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [IntegrationTheory]
    [InlineData("APPROVED")]
    [InlineData("REJECTED")]
    public async Task Approver_DecidesASubmittedChange_AndItIsAudited(string decision)
    {
        using var requester = await ClientAsync("requester.demo");
        using var approver = await ClientAsync("approver.demo");
        var change = await SubmittedAsync(requester);

        using var response = await DecideAsync(approver, change.Id, decision);
        var decided = await response.Content.ReadFromJsonAsync<ChangeBody>();
        using var again = await DecideAsync(approver, change.Id, decision);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(decision, decided!.Status);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(1L, await TestDatabase.ScalarLongAsync(
            fixture.ConnectionString,
            $"SELECT count(*) FROM audit_log WHERE action = 'CHANGE_{decision}' AND entity_id = '{change.Id}'"));
    }

    [IntegrationFact]
    public async Task Approver_CannotDecideOnTheirOwnChange()
    {
        using var approver = await ClientAsync("approver.demo");
        var change = await SubmittedAsync(approver);

        using var response = await DecideAsync(approver, change.Id, "APPROVED");
        var after = await approver.GetFromJsonAsync<ChangeBody>($"/changes/{change.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("PENDING_APPROVAL", after!.Status);
    }

    [IntegrationTheory]
    [InlineData("requester.demo")]
    [InlineData("analyst.demo")]
    [InlineData("auditor.demo")]
    [InlineData("admin.demo")]
    public async Task Decide_WithoutTheApproverRole_ReturnsForbidden(string username)
    {
        using var requester = await ClientAsync("requester.demo");
        using var client = await ClientAsync(username);
        var change = await SubmittedAsync(requester);

        using var response = await DecideAsync(client, change.Id, "APPROVED");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [IntegrationFact]
    public async Task Submit_WithoutRisk_ReturnsConflict_AndRejectWithoutComment_ReturnsBadRequest()
    {
        using var requester = await ClientAsync("requester.demo");
        using var approver = await ClientAsync("approver.demo");
        var draft = await CreateAsync(requester);

        using var submit = await requester.PostAsync($"/changes/{draft.Id}/submit", null);
        using var reject = await approver.PostAsJsonAsync($"/changes/{draft.Id}/decision", new { decision = "REJECTED" });

        Assert.Equal(HttpStatusCode.Conflict, submit.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, reject.StatusCode);
    }

    [IntegrationFact]
    public async Task ApprovedChange_IsScheduledImplementedAndCompleted()
    {
        using var requester = await ClientAsync("requester.demo");
        using var analyst = await ClientAsync("analyst.demo");
        using var approver = await ClientAsync("approver.demo");
        var change = await SubmittedAsync(requester);
        using var approved = await DecideAsync(approver, change.Id, "APPROVED");
        var window = new { start = DateTimeOffset.UtcNow.AddDays(1), end = DateTimeOffset.UtcNow.AddDays(1).AddHours(2) };

        using var forbidden = await requester.PostAsJsonAsync($"/changes/{change.Id}/schedule", window);
        using var scheduled = await analyst.PostAsJsonAsync($"/changes/{change.Id}/schedule", window);
        using var started = await TransitionAsync(analyst, change.Id, "IMPLEMENTING");
        using var completed = await TransitionAsync(analyst, change.Id, "COMPLETED");
        var after = await completed.Content.ReadFromJsonAsync<ChangeBody>();
        using var late = await TransitionAsync(analyst, change.Id, "CANCELLED");

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.OK, scheduled.StatusCode);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        Assert.Equal("COMPLETED", after!.Status);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [IntegrationFact]
    public async Task Requester_CanOnlyCancelTheirOwnChange_AndMustSayWhy()
    {
        using var requester = await ClientAsync("requester.demo");
        var change = await CreateAsync(requester);

        using var start = await TransitionAsync(requester, change.Id, "IMPLEMENTING");
        using var silent = await requester.PostAsJsonAsync($"/changes/{change.Id}/transitions", new { status = "CANCELLED" });
        using var cancelled = await TransitionAsync(requester, change.Id, "CANCELLED");

        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, silent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
    }

    private static Task<HttpResponseMessage> TransitionAsync(HttpClient client, long id, string status) =>
        client.PostAsJsonAsync($"/changes/{id}/transitions", new { status, comment = "Recorded by a test" });

    [IntegrationFact]
    public async Task DecisionComment_IsShownInTheChangeDetails()
    {
        using var requester = await ClientAsync("requester.demo");
        using var approver = await ClientAsync("approver.demo");
        var change = await SubmittedAsync(requester);
        var before = await requester.GetFromJsonAsync<ChangeBody>($"/changes/{change.Id}");

        using var decided = await DecideAsync(approver, change.Id, "REJECTED");
        var after = await requester.GetFromJsonAsync<ChangeBody>($"/changes/{change.Id}");

        Assert.Null(before!.DecisionComment);
        Assert.Equal("Reviewed by the CAB", after!.DecisionComment);
    }

    private static Task<HttpResponseMessage> DecideAsync(HttpClient client, long id, string decision) =>
        client.PostAsJsonAsync($"/changes/{id}/decision", new { decision, comment = "Reviewed by the CAB" });

    private static async Task<ChangeBody> SubmittedAsync(HttpClient client)
    {
        var change = await CreateAsync(client);
        using var risk = await client.PutAsJsonAsync($"/changes/{change.Id}/risk", new { answers = Answers() });
        risk.EnsureSuccessStatusCode();
        using var submit = await client.PostAsync($"/changes/{change.Id}/submit", null);
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        return change;
    }

    private static Dictionary<string, bool> Answers() => new()
    {
        ["PRODUCTION_IMPACT"] = true,
        ["DOWNTIME"] = false,
        ["NO_ROLLBACK"] = false,
        ["NOT_TESTED"] = false,
        ["SENSITIVE_DATA"] = false,
        ["BUSINESS_HOURS"] = false,
    };

    private static async Task<ChangeBody> CreateAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/changes", new { title = "Upgrade the database", description = "Minor version upgrade", type = "NORMAL" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ChangeBody>())!;
    }

    private async Task<HttpClient> ClientAsync(string username)
    {
        var client = fixture.Factory!.CreateClient();
        using var response = await client.PostAsJsonAsync("/auth/login", new { username, password = DemoPassword });
        response.EnsureSuccessStatusCode();
        var login = await response.Content.ReadFromJsonAsync<LoginBody>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.AccessToken);
        return client;
    }
}
