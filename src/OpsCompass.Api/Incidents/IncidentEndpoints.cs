using System.Security.Claims;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Incidents;

public static class IncidentEndpoints
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;

    public static IEndpointRouteBuilder MapIncidentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/incidents").RequireAuthorization();
        group.MapPost("/", CreateAsync);
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:long}", GetAsync);
        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreateIncidentRequest request,
        ClaimsPrincipal principal,
        IncidentService incidentService,
        CancellationToken cancellationToken)
    {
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

        var impact = IncidentLevels.Parse(request.Impact);
        if (impact is null)
        {
            errors["impact"] = [$"The impact must be one of: {IncidentLevels.AllowedValues}."];
        }

        var urgency = IncidentLevels.Parse(request.Urgency);
        if (urgency is null)
        {
            errors["urgency"] = [$"The urgency must be one of: {IncidentLevels.AllowedValues}."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var incident = await incidentService.CreateAsync(
            CurrentUser.From(principal),
            new NewIncident(title, description, impact.GetValueOrDefault(), urgency.GetValueOrDefault()),
            cancellationToken);

        return Results.Created($"/incidents/{incident.Id}", incident);
    }

    private static async Task<IResult> ListAsync(
        ClaimsPrincipal principal,
        IncidentService incidentService,
        CancellationToken cancellationToken,
        string? status = null,
        int? limit = null)
    {
        if (status is not null && !IncidentStatuses.All.Contains(status))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [$"The status must be one of: {string.Join(", ", IncidentStatuses.All)}."],
            });
        }

        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var incidents = await incidentService.ListAsync(CurrentUser.From(principal), status, take, cancellationToken);
        return Results.Ok(incidents);
    }

    private static async Task<IResult> GetAsync(
        long id,
        ClaimsPrincipal principal,
        IncidentService incidentService,
        CancellationToken cancellationToken)
    {
        // 404 both when the incident does not exist and when the caller may not see it,
        // so the API never confirms that someone else's incident exists.
        var incident = await incidentService.GetAsync(CurrentUser.From(principal), id, cancellationToken);
        return incident is null ? Results.NotFound() : Results.Ok(incident);
    }
}
