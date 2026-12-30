using System.Security.Claims;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Changes;

public static class ChangeEndpoints
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;
    private const int MaxCommentLength = 500;

    public static IEndpointRouteBuilder MapChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/changes").RequireAuthorization();
        group.MapPost("/", CreateAsync);
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:long}", GetAsync);
        group.MapGet("/risk-questions", ListRiskQuestionsAsync);
        group.MapPut("/{id:long}/risk", AssessRiskAsync);
        group.MapPost("/{id:long}/submit", SubmitAsync);
        group.MapPost("/{id:long}/decision", DecideAsync);
        group.MapPost("/{id:long}/schedule", ScheduleAsync);
        group.MapPost("/{id:long}/transitions", TransitionAsync);
        return app;
    }

    private static async Task<IResult> ListRiskQuestionsAsync(
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        return Results.Ok(await changeService.ListRiskQuestionsAsync(cancellationToken));
    }

    private static async Task<IResult> AssessRiskAsync(
        long id,
        AssessRiskRequest request,
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        if (request.Answers is null)
        {
            return InvalidAnswers("The answers are required.");
        }

        var result = await changeService.AssessRiskAsync(
            CurrentUser.From(principal), id, request.Answers, cancellationToken);

        return result.Outcome == ChangeActionOutcome.Invalid
            ? InvalidAnswers(result.Message ?? "Invalid answers.")
            : ToHttp(result);
    }

    private static async Task<IResult> SubmitAsync(
        long id,
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        return ToHttp(await changeService.SubmitAsync(CurrentUser.From(principal), id, cancellationToken));
    }

    private static async Task<IResult> DecideAsync(
        long id,
        DecideChangeRequest request,
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        var decision = request.Decision?.Trim().ToUpperInvariant();
        var comment = request.Comment?.Trim();
        var errors = new Dictionary<string, string[]>();

        if (decision is not ("APPROVED" or "REJECTED"))
        {
            errors["decision"] = ["The decision must be APPROVED or REJECTED."];
        }

        if (decision == "REJECTED" && string.IsNullOrEmpty(comment))
        {
            errors["comment"] = ["A comment is required to reject a change."];
        }

        if (comment is { Length: > MaxCommentLength })
        {
            errors["comment"] = [$"The comment can have at most {MaxCommentLength} characters."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var result = await changeService.DecideAsync(
            CurrentUser.From(principal), id, decision!, string.IsNullOrEmpty(comment) ? null : comment, cancellationToken);
        return ToHttp(result);
    }

    private static async Task<IResult> ScheduleAsync(
        long id,
        ScheduleChangeRequest request,
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        if (request.Start is null || request.End is null || request.End <= request.Start)
        {
            return InvalidWindow("Send start and end (ISO 8601 with offset), with end after start.");
        }

        var result = await changeService.ScheduleAsync(
            CurrentUser.From(principal),
            id,
            request.Start.Value.UtcDateTime,
            request.End.Value.UtcDateTime,
            cancellationToken);

        return result.Outcome == ChangeActionOutcome.Invalid
            ? InvalidWindow(result.Message ?? "Invalid window.")
            : ToHttp(result);
    }

    private static async Task<IResult> TransitionAsync(
        long id,
        ChangeTransitionRequest request,
        ClaimsPrincipal principal,
        ChangeService changeService,
        CancellationToken cancellationToken)
    {
        var status = request.Status?.Trim().ToUpperInvariant();
        var comment = request.Comment?.Trim();
        var errors = new Dictionary<string, string[]>();

        if (status is not ("IMPLEMENTING" or "COMPLETED" or "FAILED" or "CANCELLED"))
        {
            errors["status"] = ["The status must be IMPLEMENTING, COMPLETED, FAILED or CANCELLED."];
        }

        if (status is "FAILED" or "CANCELLED" && string.IsNullOrEmpty(comment))
        {
            errors["comment"] = ["A comment is required to fail or cancel a change."];
        }

        if (comment is { Length: > MaxCommentLength })
        {
            errors["comment"] = [$"The comment can have at most {MaxCommentLength} characters."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        return ToHttp(await changeService.TransitionAsync(
            CurrentUser.From(principal), id, status!, string.IsNullOrEmpty(comment) ? null : comment, cancellationToken));
    }

    private static IResult InvalidWindow(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["window"] = [message] });

    private static IResult ToHttp(ChangeActionResult result)
    {
        return result.Outcome switch
        {
            ChangeActionOutcome.Ok => Results.Ok(result.Change),
            ChangeActionOutcome.NotFound => Results.NotFound(),
            ChangeActionOutcome.Forbidden => Results.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: "Not allowed.", detail: result.Message),
            _ => Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The change is not in a state that allows this.",
                detail: result.Message),
        };
    }

    private static IResult InvalidAnswers(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["answers"] = [message] });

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
