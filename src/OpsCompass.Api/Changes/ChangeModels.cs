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
    DateTime UpdatedAtUtc);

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
