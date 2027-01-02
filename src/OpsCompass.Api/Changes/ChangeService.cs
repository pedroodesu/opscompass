using System.Text.Json;
using Dapper;
using Npgsql;
using OpsCompass.Api.Audit;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Changes;

/// <summary>Creates and reads change requests. The status machine is enforced by the database (migration 0005).</summary>
public sealed class ChangeService(IConfiguration configuration, AuditService auditService)
{
    /// <summary>Roles that see every change. Everyone else only sees the changes they requested.</summary>
    private static readonly string[] SeeAllRoles = ["ANALYST", "APPROVER", "ADMINISTRATOR", "AUDITOR"];

    /// <summary>Roles that may request a change. Auditors are read-only.</summary>
    private static readonly string[] RequestRoles = ["REQUESTER", "ANALYST", "APPROVER", "ADMINISTRATOR"];

    private const string InsertSql =
        "INSERT INTO change_requests (title, description, change_type, requester_id) " +
        "VALUES (@Title, @Description, @Type, @RequesterId) RETURNING id";

    /// <summary>Besides the requester, these roles may assess the risk of a change.</summary>
    private static readonly string[] AssessRoles = ["ANALYST", "ADMINISTRATOR"];

    /// <summary>Roles that schedule and implement changes.</summary>
    private static readonly string[] ImplementRoles = ["ANALYST", "ADMINISTRATOR"];

    private const string QuestionsSql =
        "SELECT code AS Code, prompt AS Prompt, weight AS Weight FROM risk_questions ORDER BY position";

    private const string UpsertRiskSql =
        "INSERT INTO change_risk_assessments (change_id, answers, assessed_by) " +
        "VALUES (@Id, CAST(@Answers AS jsonb), @UserId) " +
        "ON CONFLICT (change_id) DO UPDATE SET answers = EXCLUDED.answers, assessed_by = EXCLUDED.assessed_by " +
        "RETURNING score AS Score, risk_level AS Level";

    private const string SelectSql =
        "SELECT c.id AS Id, c.title AS Title, c.description AS Description, c.change_type AS Type, " +
        "c.status AS Status, c.requester_id AS RequesterId, rq.username AS RequesterUsername, " +
        "c.decided_by AS DecidedById, d.username AS DecidedByUsername, c.decided_at AS DecidedAt, " +
        "c.created_at AS CreatedAt, c.updated_at AS UpdatedAt, ra.score AS RiskScore, ra.risk_level AS RiskLevel, " +
        "ra.assessed_by AS AssessedById, au.username AS AssessedByUsername, ra.assessed_at AS AssessedAt, " +
        "c.scheduled_start AS ScheduledStart, c.scheduled_end AS ScheduledEnd, c.started_at AS StartedAt, c.finished_at AS FinishedAt, " +
        "(SELECT a.reason FROM audit_log a WHERE a.entity_type = 'change' AND a.entity_id = c.id::text " +
        "AND a.action IN ('CHANGE_APPROVED', 'CHANGE_REJECTED') ORDER BY a.id DESC LIMIT 1) AS DecisionComment " +
        "FROM change_requests c JOIN users rq ON rq.id = c.requester_id " +
        "LEFT JOIN users d ON d.id = c.decided_by " +
        "LEFT JOIN change_risk_assessments ra ON ra.change_id = c.id " +
        "LEFT JOIN users au ON au.id = ra.assessed_by ";

    private const string VisibilityFilter = "(@SeeAll OR c.requester_id = @UserId)";

    public static bool CanRequest(CurrentUser user) => user.IsInAnyRole(RequestRoles);

    public async Task<ChangeResponse> CreateAsync(
        CurrentUser user,
        NewChange change,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var id = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            InsertSql,
            new { change.Title, change.Description, change.Type, RequesterId = user.Id },
            transaction,
            cancellationToken: cancellationToken));

        // The change and its audit event are saved together or not at all.
        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                "CHANGE_CREATED",
                "change",
                id.ToString(),
                Details: new { type = change.Type }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return await GetAsync(user, id, cancellationToken)
            ?? throw new InvalidOperationException("The change that was just created could not be read back.");
    }

    /// <summary>Returns the change, or null when it does not exist or the caller may not see it.</summary>
    public async Task<ChangeResponse?> GetAsync(CurrentUser user, long id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var row = await connection.QuerySingleOrDefaultAsync<ChangeRow>(new CommandDefinition(
            SelectSql + "WHERE c.id = @Id AND " + VisibilityFilter,
            new { Id = id, SeeAll = user.IsInAnyRole(SeeAllRoles), UserId = user.Id },
            cancellationToken: cancellationToken));

        return row is null ? null : ToResponse(row);
    }

    public async Task<IReadOnlyList<ChangeResponse>> ListAsync(
        CurrentUser user,
        string? status,
        string? type,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var rows = await connection.QueryAsync<ChangeRow>(new CommandDefinition(
            SelectSql + "WHERE " + VisibilityFilter + " AND (@Status IS NULL OR c.status = @Status) " +
            "AND (@Type IS NULL OR c.change_type = @Type) ORDER BY c.id DESC LIMIT @Limit",
            new { SeeAll = user.IsInAnyRole(SeeAllRoles), UserId = user.Id, Status = status, Type = type, Limit = limit },
            cancellationToken: cancellationToken));

        return rows.Select(ToResponse).ToList();
    }

    public async Task<IReadOnlyList<RiskQuestion>> ListRiskQuestionsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<QuestionRow>(
            new CommandDefinition(QuestionsSql, cancellationToken: cancellationToken));
        return rows.Select(row => new RiskQuestion(row.Code, row.Prompt, row.Weight)).ToList();
    }

    /// <summary>Saves or replaces the risk answers of a DRAFT change. The database computes the score.</summary>
    public async Task<ChangeActionResult> AssessRiskAsync(
        CurrentUser user,
        long id,
        IReadOnlyDictionary<string, bool> answers,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var requesterId = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
            "SELECT requester_id FROM change_requests WHERE id = @Id FOR UPDATE",
            new { Id = id },
            transaction,
            cancellationToken: cancellationToken));

        if (requesterId is null || !(user.IsInAnyRole(SeeAllRoles) || requesterId == user.Id))
        {
            return new ChangeActionResult(ChangeActionOutcome.NotFound);
        }

        // Auditors are read-only, even for a change they can see.
        if (!CanRequest(user) || !(user.IsInAnyRole(AssessRoles) || requesterId == user.Id))
        {
            return new ChangeActionResult(ChangeActionOutcome.Forbidden, Message: "You cannot assess the risk of this change.");
        }

        RiskRow risk;
        try
        {
            risk = await connection.QuerySingleAsync<RiskRow>(new CommandDefinition(
                UpsertRiskSql,
                new { Id = id, Answers = JsonSerializer.Serialize(answers), UserId = user.Id },
                transaction,
                cancellationToken: cancellationToken));
        }
        catch (PostgresException exception) when (exception.SqlState == "OC004")
        {
            return new ChangeActionResult(ChangeActionOutcome.Invalid, Message: exception.MessageText);
        }
        catch (PostgresException exception) when (exception.SqlState == "OC002")
        {
            return new ChangeActionResult(ChangeActionOutcome.Conflict, Message: exception.MessageText);
        }

        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                "CHANGE_RISK_ASSESSED",
                "change",
                id.ToString(),
                Details: new { score = risk.Score, level = risk.Level, answers }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        var change = await GetAsync(user, id, cancellationToken)
            ?? throw new InvalidOperationException("The change that was just assessed could not be read back.");
        return new ChangeActionResult(ChangeActionOutcome.Ok, change);
    }

    /// <summary>Sends a DRAFT change to the CAB. The database refuses it without a risk assessment.</summary>
    public async Task<ChangeActionResult> SubmitAsync(CurrentUser user, long id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var current = await LockAsync(connection, transaction, id, cancellationToken);
        if (current is null || !(user.IsInAnyRole(SeeAllRoles) || current.RequesterId == user.Id))
        {
            return new ChangeActionResult(ChangeActionOutcome.NotFound);
        }

        if (!CanRequest(user) || !(user.IsInAnyRole(AssessRoles) || current.RequesterId == user.Id))
        {
            return new ChangeActionResult(ChangeActionOutcome.Forbidden, Message: "You cannot submit this change.");
        }

        if (current.Status != "DRAFT")
        {
            return new ChangeActionResult(ChangeActionOutcome.Conflict, Message: "Only a DRAFT change can be submitted.");
        }

        try
        {
            foreach (var status in new[] { "SUBMITTED", "PENDING_APPROVAL" })
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "UPDATE change_requests SET status = @Status WHERE id = @Id",
                    new { Status = status, Id = id },
                    transaction,
                    cancellationToken: cancellationToken));
            }
        }
        catch (PostgresException exception) when (exception.SqlState == "OC002")
        {
            return new ChangeActionResult(ChangeActionOutcome.Conflict, Message: exception.MessageText);
        }

        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(user.Username, user.Id, "CHANGE_SUBMITTED", "change", id.ToString()),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return await ReadBackAsync(user, id, cancellationToken);
    }

    /// <summary>
    /// Approves or rejects a change. Who may decide is enforced by the database: only an approver,
    /// and never the requester.
    /// </summary>
    public async Task<ChangeActionResult> DecideAsync(
        CurrentUser user,
        long id,
        string decision,
        string? comment,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var current = await LockAsync(connection, transaction, id, cancellationToken);
        if (current is null || !(user.IsInAnyRole(SeeAllRoles) || current.RequesterId == user.Id))
        {
            return new ChangeActionResult(ChangeActionOutcome.NotFound);
        }

        if (current.Status != "PENDING_APPROVAL")
        {
            return new ChangeActionResult(
                ChangeActionOutcome.Conflict, Message: "Only a change in PENDING_APPROVAL can be decided.");
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE change_requests SET status = @Decision, decided_by = @UserId WHERE id = @Id",
                new { Decision = decision, UserId = user.Id, Id = id },
                transaction,
                cancellationToken: cancellationToken));
        }
        catch (PostgresException exception) when (exception.SqlState == "OC005")
        {
            return new ChangeActionResult(ChangeActionOutcome.Forbidden, Message: exception.MessageText);
        }
        catch (PostgresException exception) when (exception.ConstraintName == "ck_changes_no_self_approval")
        {
            return new ChangeActionResult(
                ChangeActionOutcome.Forbidden, Message: "You cannot decide on your own change.");
        }

        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                decision == "APPROVED" ? "CHANGE_APPROVED" : "CHANGE_REJECTED",
                "change",
                id.ToString(),
                comment),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return await ReadBackAsync(user, id, cancellationToken);
    }

    private static Task<LockedChange?> LockAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        long id,
        CancellationToken cancellationToken)
    {
        return connection.QuerySingleOrDefaultAsync<LockedChange>(new CommandDefinition(
            "SELECT status AS Status, requester_id AS RequesterId FROM change_requests WHERE id = @Id FOR UPDATE",
            new { Id = id },
            transaction,
            cancellationToken: cancellationToken));
    }

    private async Task<ChangeActionResult> ReadBackAsync(CurrentUser user, long id, CancellationToken cancellationToken)
    {
        var change = await GetAsync(user, id, cancellationToken)
            ?? throw new InvalidOperationException("The change that was just updated could not be read back.");
        return new ChangeActionResult(ChangeActionOutcome.Ok, change);
    }

    /// <summary>Plans the window of an APPROVED change.</summary>
    public async Task<ChangeActionResult> ScheduleAsync(
        CurrentUser user,
        long id,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var current = await LockAsync(connection, transaction, id, cancellationToken);
        if (current is null || !(user.IsInAnyRole(SeeAllRoles) || current.RequesterId == user.Id))
        {
            return new ChangeActionResult(ChangeActionOutcome.NotFound);
        }

        if (!user.IsInAnyRole(ImplementRoles))
        {
            return new ChangeActionResult(
                ChangeActionOutcome.Forbidden, Message: "Only analysts and administrators schedule changes.");
        }

        if (current.Status != "APPROVED")
        {
            return new ChangeActionResult(ChangeActionOutcome.Conflict, Message: "Only an APPROVED change can be scheduled.");
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE change_requests SET status = 'SCHEDULED', scheduled_start = @Start, scheduled_end = @End " +
                "WHERE id = @Id",
                new { Start = startUtc, End = endUtc, Id = id },
                transaction,
                cancellationToken: cancellationToken));
        }
        catch (PostgresException exception) when (exception.SqlState == "OC006")
        {
            return new ChangeActionResult(ChangeActionOutcome.Invalid, Message: exception.MessageText);
        }

        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                "CHANGE_SCHEDULED",
                "change",
                id.ToString(),
                Details: new { start = startUtc, end = endUtc }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return await ReadBackAsync(user, id, cancellationToken);
    }

    /// <summary>
    /// Starts, completes, fails or cancels a change. The database refuses paths that are not allowed.
    /// The requester may only cancel.
    /// </summary>
    public async Task<ChangeActionResult> TransitionAsync(
        CurrentUser user,
        long id,
        string status,
        string? comment,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var current = await LockAsync(connection, transaction, id, cancellationToken);
        if (current is null || !(user.IsInAnyRole(SeeAllRoles) || current.RequesterId == user.Id))
        {
            return new ChangeActionResult(ChangeActionOutcome.NotFound);
        }

        var ownCancel = status == "CANCELLED" && current.RequesterId == user.Id && CanRequest(user);
        if (!ownCancel && !user.IsInAnyRole(ImplementRoles))
        {
            return new ChangeActionResult(ChangeActionOutcome.Forbidden, Message: "You cannot do this to the change.");
        }

        // Without this, asking for the current status would succeed and be audited twice.
        if (current.Status == status)
        {
            return new ChangeActionResult(ChangeActionOutcome.Conflict, Message: $"The change is already {status}.");
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE change_requests SET status = @Status WHERE id = @Id",
                new { Status = status, Id = id },
                transaction,
                cancellationToken: cancellationToken));
        }
        catch (PostgresException exception) when (exception.SqlState is "OC001" or "OC002")
        {
            return new ChangeActionResult(ChangeActionOutcome.Conflict, Message: exception.MessageText);
        }

        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                "CHANGE_STATUS_CHANGED",
                "change",
                id.ToString(),
                comment,
                new { from = current.Status, to = status }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return await ReadBackAsync(user, id, cancellationToken);
    }

    private static DateTime? AsUtc(DateTime? value) =>
        value is null ? null : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc);

    private static ChangeResponse ToResponse(ChangeRow row)
    {
        return new ChangeResponse(
            row.Id,
            $"CHG-{row.Id:D6}",
            row.Title,
            row.Description,
            row.Type,
            row.Status,
            new ChangeUserRef(row.RequesterId, row.RequesterUsername),
            row.DecidedById is null ? null : new ChangeUserRef(row.DecidedById.Value, row.DecidedByUsername ?? string.Empty),
            row.DecidedAt is null ? null : DateTime.SpecifyKind(row.DecidedAt.Value, DateTimeKind.Utc),
            DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc),
            DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc),
            row.AssessedById is null
                ? null
                : new RiskResponse(
                    row.RiskScore.GetValueOrDefault(),
                    row.RiskLevel ?? string.Empty,
                    new ChangeUserRef(row.AssessedById.Value, row.AssessedByUsername ?? string.Empty),
                    DateTime.SpecifyKind(row.AssessedAt.GetValueOrDefault(), DateTimeKind.Utc)),
            AsUtc(row.ScheduledStart),
            AsUtc(row.ScheduledEnd),
            AsUtc(row.StartedAt),
            AsUtc(row.FinishedAt),
            row.DecisionComment);
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Connection string 'Default' is not configured.");
        }

        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    internal sealed class LockedChange
    {
        public string Status { get; set; } = string.Empty;

        public Guid RequesterId { get; set; }
    }

    internal sealed class QuestionRow
    {
        public string Code { get; set; } = string.Empty;

        public string Prompt { get; set; } = string.Empty;

        public int Weight { get; set; }
    }

    internal sealed class RiskRow
    {
        public int Score { get; set; }

        public string Level { get; set; } = string.Empty;
    }

    internal sealed class ChangeRow
    {
        public long Id { get; set; }

        public string Title { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string Type { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        public Guid RequesterId { get; set; }

        public string RequesterUsername { get; set; } = string.Empty;

        public Guid? DecidedById { get; set; }

        public string? DecidedByUsername { get; set; }

        public DateTime? DecidedAt { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime UpdatedAt { get; set; }

        public int? RiskScore { get; set; }

        public string? RiskLevel { get; set; }

        public Guid? AssessedById { get; set; }

        public string? AssessedByUsername { get; set; }

        public DateTime? AssessedAt { get; set; }

        public DateTime? ScheduledStart { get; set; }

        public DateTime? ScheduledEnd { get; set; }

        public DateTime? StartedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        public string? DecisionComment { get; set; }
    }
}
