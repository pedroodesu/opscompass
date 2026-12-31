using System.Net;
using System.Net.Http.Headers;

namespace OpsCompass.Api.Tests.Database;

public class IndicatorTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    public sealed record IndicatorsBody(long ChangesOpened, decimal? ChangeSuccessPct);

    [IntegrationFact]
    public async Task Indicators_CountWhatWasOpenedInThePeriod()
    {
        using var analyst = await ClientAsync("analyst.demo");
        var before = await analyst.GetFromJsonAsync<IndicatorsBody>("/indicators");

        using var created = await analyst.PostAsJsonAsync(
            "/changes", new { title = "Count me", description = "For the indicators", type = "NORMAL" });
        created.EnsureSuccessStatusCode();
        var after = await analyst.GetFromJsonAsync<IndicatorsBody>("/indicators");
        var old = await analyst.GetFromJsonAsync<IndicatorsBody>(
            "/indicators?from=2000-01-01T00:00:00Z&to=2000-02-01T00:00:00Z");

        Assert.Equal(before!.ChangesOpened + 1, after!.ChangesOpened);
        Assert.Equal(0L, old!.ChangesOpened);
        Assert.Null(old.ChangeSuccessPct);
    }

    [IntegrationTheory]
    [InlineData("requester.demo", "/indicators", HttpStatusCode.Forbidden)]
    [InlineData("auditor.demo", "/indicators", HttpStatusCode.OK)]
    [InlineData("analyst.demo", "/indicators?from=2027-01-02T00:00:00Z&to=2027-01-01T00:00:00Z", HttpStatusCode.BadRequest)]
    public async Task Indicators_CheckRoleAndPeriod(string username, string url, HttpStatusCode expected)
    {
        using var client = await ClientAsync(username);

        using var response = await client.GetAsync(url);

        Assert.Equal(expected, response.StatusCode);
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
