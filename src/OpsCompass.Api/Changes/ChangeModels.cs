namespace OpsCompass.Api.Changes;

public sealed record CreateChangeRequest(string? Title, string? Description, string? Type);

public sealed record NewChange(string Title, string Description, string Type);

public sealed record ChangeUserRef(Guid Id, string Username);

public sealed record ChangeResponse(
    long Id,
    string Number,
    string Title,
    string Description,
    string Type,
    string Status,
    ChangeUserRef Requester,
    ChangeUserRef? DecidedBy,
    DateTime? DecidedAtUtc,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    RiskResponse? Risk,
    DateTime? ScheduledStartUtc,
    DateTime? ScheduledEndUtc,
    DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc,
    string? DecisionComment);

/// <summary>Score (0 to 100) and level (LOW, MEDIUM, HIGH), both computed by the database.</summary>
public sealed record RiskResponse(int Score, string Level, ChangeUserRef AssessedBy, DateTime AssessedAtUtc);

public sealed record RiskQuestion(string Code, string Prompt, int Weight);

public sealed record AssessRiskRequest(Dictionary<string, bool>? Answers);

public sealed record DecideChangeRequest(string? Decision, string? Comment);

public sealed record ScheduleChangeRequest(DateTimeOffset? Start, DateTimeOffset? End);

public sealed record ChangeTransitionRequest(string? Status, string? Comment);

public enum ChangeActionOutcome
{
    Ok,
    NotFound,
    Forbidden,
    Conflict,
    Invalid,
}

public sealed record ChangeActionResult(ChangeActionOutcome Outcome, ChangeResponse? Change = null, string? Message = null);

public static class ChangeTypes
{
    public static readonly IReadOnlyList<string> All = ["STANDARD", "NORMAL", "EMERGENCY"];
}

public static class ChangeStatuses
{
    public static readonly IReadOnlyList<string> All =
    [
        "DRAFT", "SUBMITTED", "PENDING_APPROVAL", "APPROVED", "REJECTED",
        "SCHEDULED", "IMPLEMENTING", "COMPLETED", "FAILED", "CANCELLED",
    ];
}
