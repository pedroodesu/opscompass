using System.Security.Claims;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Indicators;

public static class IndicatorEndpoints
{
    private const int DefaultDays = 30;

    /// <summary>Requesters only see their own records, so they do not get totals of everyone's.</summary>
    private static readonly string[] AllowedRoles = ["ANALYST", "APPROVER", "ADMINISTRATOR", "AUDITOR"];

    public static IEndpointRouteBuilder MapIndicatorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/indicators", GetAsync).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> GetAsync(
        ClaimsPrincipal principal,
        IndicatorService indicatorService,
        CancellationToken cancellationToken,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null)
    {
        if (!CurrentUser.From(principal).IsInAnyRole(AllowedRoles))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: "Not allowed.", detail: "Your role cannot see indicators.");
        }

        var toUtc = to?.UtcDateTime ?? DateTime.UtcNow;
        var fromUtc = from?.UtcDateTime ?? toUtc.AddDays(-DefaultDays);
        if (fromUtc >= toUtc)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["period"] = ["from must be before to."] });
        }

        return Results.Ok(await indicatorService.GetAsync(fromUtc, toUtc, cancellationToken));
    }
}
