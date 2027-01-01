using OpsCompass.Api.Security;

namespace OpsCompass.Api.Indicators;

public static class IndicatorEndpoints
{
    private const int DefaultDays = 30;

    public static IEndpointRouteBuilder MapIndicatorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/indicators", GetAsync).RequireAuthorization(Policies.IndicatorReader);
        return app;
    }

    private static async Task<IResult> GetAsync(
        IndicatorService indicatorService,
        CancellationToken cancellationToken,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null)
    {
        var toUtc = to?.UtcDateTime ?? DateTime.UtcNow;
        var fromUtc = from?.UtcDateTime ?? toUtc.AddDays(-DefaultDays);
        if (fromUtc >= toUtc)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["period"] = ["from must be before to."] });
        }

        return Results.Ok(await indicatorService.GetAsync(fromUtc, toUtc, cancellationToken));
    }
}
