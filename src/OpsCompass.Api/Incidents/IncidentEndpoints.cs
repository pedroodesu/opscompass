using System.Security.Claims;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Incidents;

public static class IncidentEndpoints
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;
    private const int MaxReasonLength = 500;
    private const int MaxResolutionLength = 5000;

    public static IEndpointRouteBuilder MapIncidentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/incidents").RequireAuthorization();
        group.MapPost("/", CreateAsync).RequireAuthorization(Policies.RecordWriter);
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:long}", GetAsync);
        group.MapPost("/{id:long}/assign", AssignAsync).RequireAuthorization(Policies.IncidentAssigner);
        group.MapPost("/{id:long}/transitions", ChangeStatusAsync);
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
        string? sla = null,
        int? limit = null)
    {
        if (status is not null && !IncidentStatuses.All.Contains(status))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["status"] = [$"The status must be one of: {string.Join(", ", IncidentStatuses.All)}."],
            });
        }

        if (sla is not null && !SlaStates.All.Contains(sla))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["sla"] = [$"The SLA state must be one of: {string.Join(", ", SlaStates.All)}."],
            });
        }

        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var incidents = await incidentService.ListAsync(CurrentUser.From(principal), status, sla, take, cancellationToken);
        return Results.Ok(incidents);
    }

    private static async Task<IResult> AssignAsync(
        long id,
        AssignIncidentRequest request,
        ClaimsPrincipal principal,
        IncidentService incidentService,
        CancellationToken cancellationToken)
    {
        var assignee = request.AssigneeUsername?.Trim().ToLowerInvariant();
        var reason = request.Reason?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrEmpty(assignee))
        {
            errors["assigneeUsername"] = ["The assignee username is required."];
        }

        if (reason is { Length: > MaxReasonLength })
        {
            errors["reason"] = [$"The reason can have at most {MaxReasonLength} characters."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await incidentService.AssignAsync(
            CurrentUser.From(principal), id, assignee!, string.IsNullOrEmpty(reason) ? null : reason, cancellationToken);
        return ToHttp(result);
    }

    private static async Task<IResult> ChangeStatusAsync(
        long id,
        ChangeStatusRequest request,
        ClaimsPrincipal principal,
        IncidentService incidentService,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();

        var toStatus = request.ToStatus?.Trim().ToUpperInvariant();
        if (toStatus is null || !IncidentStatuses.All.Contains(toStatus))
        {
            errors["toStatus"] = [$"The status must be one of: {string.Join(", ", IncidentStatuses.All)}."];
        }

        var reason = request.Reason?.Trim();
        var resolution = request.Resolution?.Trim();

        if (toStatus is "PENDING" or "REOPENED" && string.IsNullOrEmpty(reason))
        {
            errors["reason"] = [$"A reason is required to move an incident to {toStatus}."];
        }

        if (reason is { Length: > MaxReasonLength })
        {
            errors["reason"] = [$"The reason can have at most {MaxReasonLength} characters."];
        }

        if (toStatus == "RESOLVED" && string.IsNullOrEmpty(resolution))
        {
            errors["resolution"] = ["A resolution text is required to resolve an incident."];
        }

        if (resolution is { Length: > MaxResolutionLength })
        {
            errors["resolution"] = [$"The resolution can have at most {MaxResolutionLength} characters."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await incidentService.ChangeStatusAsync(
            CurrentUser.From(principal),
            id,
            toStatus!,
            string.IsNullOrEmpty(reason) ? null : reason,
            string.IsNullOrEmpty(resolution) ? null : resolution,
            cancellationToken);
        return ToHttp(result);
    }

    private static IResult ToHttp(IncidentActionResult result)
    {
        return result.Outcome switch
        {
            IncidentActionOutcome.Ok => Results.Ok(result.Incident),
            IncidentActionOutcome.NotFound => Results.NotFound(),
            IncidentActionOutcome.Forbidden => Results.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: "Not allowed.", detail: result.Message),
            IncidentActionOutcome.Conflict => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The incident is not in a state that allows this change.",
                detail: result.Message),
            _ => Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [result.Field ?? "request"] = [result.Message ?? "Invalid request."],
            }),
        };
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
