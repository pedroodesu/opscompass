using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace OpsCompass.Api.Tests.Database;

/// <summary>Which role passes each protected endpoint. An empty body is enough: roles are checked first.</summary>
public class AuthorizationTests(SeededApiFixture fixture) : IClassFixture<SeededApiFixture>
{
    private const string DemoPassword = "OpsCompass#Demo1";

    public sealed record LoginBody(string AccessToken);

    [IntegrationTheory]
    [InlineData("POST", "/incidents", "requester analyst approver admin")]
    [InlineData("POST", "/changes", "requester analyst approver admin")]
    [InlineData("POST", "/incidents/999999/assign", "analyst admin")]
    [InlineData("POST", "/changes/999999/schedule", "analyst admin")]
    [InlineData("POST", "/changes/999999/decision", "approver")]
    [InlineData("GET", "/indicators", "analyst approver admin auditor")]
    [InlineData("GET", "/audit", "admin auditor")]
    public async Task OnlyTheListedRoles_PassTheEndpoint(string method, string url, string allowed)
    {
        foreach (var role in new[] { "requester", "analyst", "approver", "admin", "auditor" })
        {
            using var client = await ClientAsync($"{role}.demo");
            using var request = new HttpRequestMessage(new HttpMethod(method), url);
            if (method == "POST")
            {
                request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request);

            Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
            var passed = response.StatusCode != HttpStatusCode.Forbidden;
            Assert.True(passed == allowed.Split(' ').Contains(role), $"{role} {method} {url}: {response.StatusCode}");
        }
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
