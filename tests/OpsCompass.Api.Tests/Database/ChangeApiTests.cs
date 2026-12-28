using System.Net;
using System.Net.Http.Headers;

namespace OpsCompass.Api.Tests.Database;

public class ChangeApiTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    public sealed record ChangeBody(long Id, string Number, string Type, string Status);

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
