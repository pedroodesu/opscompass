using System.Security.Claims;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Changes;

public static class ChangeEndpoints
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;

    public static IEndpointRouteBuilder MapChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/changes").RequireAuthorization();
        group.MapPost("/", CreateAsync);
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:long}", GetAsync);
        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreateChangeRequest request,
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        var user = CurrentUser.From(principal);
        if (!ChangeService.CanRequest(user))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: "Not allowed.", detail: "Your role cannot request changes.");
        }

        var errors = new Dictionary<string, string[]>();

        var title = request.Title?.Trim() ?? string.Empty;
        if (title.Length is < 3 or > 200)
        {
            errors["title"] = ["The title must have between 3 and 200 characters."];
        }

        var description = request.Description?.Trim() ?? string.Empty;
        if (description.Length is < 1 or > 5000)
        {
            errors["description"] = ["The description must have between 1 and 5000 characters."];
        }

        var type = request.Type?.Trim().ToUpperInvariant();
        if (type is null || !ChangeTypes.All.Contains(type))
        {
            errors["type"] = [$"The type must be one of: {string.Join(", ", ChangeTypes.All)}."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var change = await changeService.CreateAsync(user, new NewChange(title, description, type!), cancellationToken);
        return Results.Created($"/changes/{change.Id}", change);
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken,
        string? status = null,
        string? type = null,
        int? limit = null)
    {
        if (status is not null && !ChangeStatuses.All.Contains(status))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [$"The status must be one of: {string.Join(", ", ChangeStatuses.All)}."],
            });
        }

        if (type is not null && !ChangeTypes.All.Contains(type))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["type"] = [$"The type must be one of: {string.Join(", ", ChangeTypes.All)}."],
            });
        }

        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var changes = await changeService.ListAsync(CurrentUser.From(principal), status, type, take, cancellationToken);
        return Results.Ok(changes);
    }

    private static async Task<IResult> GetAsync(
        long id,
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        // 404 also when the caller may not see it, so the API never confirms that it exists.
        var change = await changeService.GetAsync(CurrentUser.From(principal), id, cancellationToken);
        return change is null ? Results.NotFound() : Results.Ok(change);
    }
}
