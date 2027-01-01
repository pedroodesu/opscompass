using OpsCompass.Api.Security;

namespace OpsCompass.Api.Audit;

public static class AuditEndpoints
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/audit", ListAsync).RequireAuthorization(Policies.AuditReader);
        return app;
    }

    private static async Task<IResult> ListAsync(
        AuditService auditService,
        CancellationToken cancellationToken,
        int? limit = null)
    {
        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var entries = await auditService.ListRecentAsync(take, cancellationToken);
        return Results.Ok(entries);
    }
}
