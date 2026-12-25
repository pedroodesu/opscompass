namespace OpsCompass.Api.Incidents;

public sealed record CreateIncidentRequest(string? Title, string? Description, string? Impact, string? Urgency);

public sealed record NewIncident(string Title, string Description, short Impact, short Urgency);

public sealed record AssignIncidentRequest(string? AssigneeUsername, string? Reason);

public sealed record ChangeStatusRequest(string? ToStatus, string? Reason, string? Resolution);

public enum IncidentActionOutcome
{
    Ok,
    NotFound,
    Forbidden,
    Conflict,
    Invalid,
}

/// <summary>The result of assigning an incident or changing its status.</summary>
public sealed record IncidentActionResult(
    IncidentActionOutcome Outcome,
    IncidentResponse? Incident = null,
    string? Message = null,
    string? Field = null)
{
    public static IncidentActionResult Ok(IncidentResponse incident) => new(IncidentActionOutcome.Ok, incident);

    public static IncidentActionResult NotFound() => new(IncidentActionOutcome.NotFound);

    public static IncidentActionResult Forbidden(string message) => new(IncidentActionOutcome.Forbidden, Message: message);

    public static IncidentActionResult Conflict(string message) => new(IncidentActionOutcome.Conflict, Message: message);

    public static IncidentActionResult Invalid(string field, string message) =>
        new(IncidentActionOutcome.Invalid, Message: message, Field: field);
}

public sealed record UserRef(Guid Id, string Username);

public sealed record IncidentResponse(
    long Id,
    string Number,
    string Title,
    string Description,
    string Impact,
    string Urgency,
    string Priority,
    string Status,
    UserRef Requester,
    UserRef? Assignee,
    string? Resolution,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? ResolvedAtUtc,
    DateTime? ClosedAtUtc);

/// <summary>Impact and urgency as people write them (HIGH, MEDIUM, LOW) and as the database stores them (1, 2, 3).</summary>
public static class IncidentLevels
{
    public const string AllowedValues = "HIGH, MEDIUM, LOW";

    public static short? Parse(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "HIGH" => 1,
        "MEDIUM" => 2,
        "LOW" => 3,
        _ => null,
    };

    public static string ToName(short level) => level switch
    {
        1 => "HIGH",
        2 => "MEDIUM",
        3 => "LOW",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown impact or urgency level."),
    };

    public static string ToPriorityName(short priority) => "P" + priority;
}

public static class IncidentStatuses
{
    public static readonly IReadOnlyList<string> All =
        ["NEW", "IN_PROGRESS", "PENDING", "RESOLVED", "CLOSED", "REOPENED"];
}
