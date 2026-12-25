using Dapper;
using Npgsql;
using OpsCompass.Api.Audit;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Incidents;

/// <summary>Creates and reads incidents. The business rules (priority, status changes) are enforced by the database.</summary>
public sealed class IncidentService(IConfiguration configuration, AuditService auditService)
{
    /// <summary>Roles that see every incident. Everyone else only sees the incidents they opened.</summary>
    private static readonly string[] SeeAllRoles = ["ANALYST", "ADMINISTRATOR", "AUDITOR"];

    /// <summary>Roles that work on incidents: assign them and move them through the status machine.</summary>
    private static readonly string[] WorkRoles = ["ANALYST", "ADMINISTRATOR"];

    /// <summary>Error codes raised by the incident trigger (migration 0003) and by its CHECK constraints.</summary>
    private static readonly string[] BusinessRuleSqlStates = ["OC001", "OC002", "OC003", "23514"];

    private const string LockSql =
        "SELECT i.status AS Status, i.requester_id AS RequesterId, i.assignee_id AS AssigneeId, " +
        "asg.username AS AssigneeUsername FROM incidents i LEFT JOIN users asg ON asg.id = i.assignee_id " +
        "WHERE i.id = @Id FOR UPDATE OF i";

    private const string EligibleAssigneeSql =
        "SELECT u.id AS Id, u.username AS Username FROM users u WHERE u.username = @Username AND u.is_active " +
        "AND EXISTS (SELECT 1 FROM user_roles ur JOIN roles r ON r.id = ur.role_id " +
        "WHERE ur.user_id = u.id AND r.code IN ('ANALYST', 'ADMINISTRATOR'))";

    private const string AssignSql = "UPDATE incidents SET assignee_id = @AssigneeId WHERE id = @Id";

    private const string ChangeStatusSql =
        "UPDATE incidents SET status = @ToStatus, " +
        "assignee_id = CASE WHEN @ToStatus = 'IN_PROGRESS' THEN COALESCE(assignee_id, @UserId) ELSE assignee_id END, " +
        "resolution = CASE WHEN @ToStatus = 'RESOLVED' THEN @Resolution ELSE resolution END " +
        "WHERE id = @Id";

    private const string InsertSql =
        "INSERT INTO incidents (title, description, impact, urgency, requester_id) " +
        "VALUES (@Title, @Description, @Impact, @Urgency, @RequesterId) " +
        "RETURNING id AS Id, priority AS Priority";

    private const string SelectSql =
        "SELECT i.id AS Id, i.title AS Title, i.description AS Description, i.impact AS Impact, " +
        "i.urgency AS Urgency, i.priority AS Priority, i.status AS Status, " +
        "i.requester_id AS RequesterId, rq.username AS RequesterUsername, " +
        "i.assignee_id AS AssigneeId, asg.username AS AssigneeUsername, i.resolution AS Resolution, " +
        "i.created_at AS CreatedAt, i.updated_at AS UpdatedAt, i.resolved_at AS ResolvedAt, i.closed_at AS ClosedAt, " +
        "s.response_target_minutes AS ResponseTargetMinutes, s.response_due_at AS ResponseDueAt, " +
        "s.response_state AS ResponseState, s.resolution_target_minutes AS ResolutionTargetMinutes, " +
        "s.resolution_due_at AS ResolutionDueAt, s.resolution_state AS ResolutionState " +
        "FROM incidents i JOIN users rq ON rq.id = i.requester_id " +
        "LEFT JOIN users asg ON asg.id = i.assignee_id " +
        "JOIN incident_sla s ON s.incident_id = i.id ";

    private const string VisibilityFilter = "(@SeeAll OR i.requester_id = @UserId)";

    public async Task<IncidentResponse> CreateAsync(
        CurrentUser user,
        NewIncident incident,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var inserted = await connection.QuerySingleAsync<InsertedRow>(new CommandDefinition(
            InsertSql,
            new { incident.Title, incident.Description, incident.Impact, incident.Urgency, RequesterId = user.Id },
            transaction,
            cancellationToken: cancellationToken));

        // The incident and its audit event are saved together or not at all.
        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                "INCIDENT_CREATED",
                "incident",
                inserted.Id.ToString(),
                Details: new
                {
                    impact = IncidentLevels.ToName(incident.Impact),
                    urgency = IncidentLevels.ToName(incident.Urgency),
                    priority = IncidentLevels.ToPriorityName(inserted.Priority),
                }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return await GetAsync(user, inserted.Id, cancellationToken)
            ?? throw new InvalidOperationException("The incident that was just created could not be read back.");
    }

    /// <summary>Returns the incident, or null when it does not exist or the caller may not see it.</summary>
    public async Task<IncidentResponse?> GetAsync(CurrentUser user, long id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var row = await connection.QuerySingleOrDefaultAsync<IncidentRow>(new CommandDefinition(
            SelectSql + "WHERE i.id = @Id AND " + VisibilityFilter,
            new { Id = id, SeeAll = CanSeeAll(user), UserId = user.Id },
            cancellationToken: cancellationToken));

        return row is null ? null : ToResponse(row);
    }

    public async Task<IReadOnlyList<IncidentResponse>> ListAsync(
        CurrentUser user,
        string? status,
        string? sla,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var rows = await connection.QueryAsync<IncidentRow>(new CommandDefinition(
            SelectSql + "WHERE " + VisibilityFilter + " AND (@Status IS NULL OR i.status = @Status) " +
            "AND (@Sla IS NULL OR s.response_state = @Sla OR s.resolution_state = @Sla) " +
            "ORDER BY i.id DESC LIMIT @Limit",
            new { SeeAll = CanSeeAll(user), UserId = user.Id, Status = status, Sla = sla, Limit = limit },
            cancellationToken: cancellationToken));

        return rows.Select(ToResponse).ToList();
    }

    /// <summary>Assigns the incident to an active analyst or administrator. Only those roles may assign.</summary>
    public async Task<IncidentActionResult> AssignAsync(
        CurrentUser user,
        long id,
        string assigneeUsername,
        string? reason,
        CancellationToken cancellationToken)
    {
        if (!user.IsInAnyRole(WorkRoles))
        {
            return IncidentActionResult.Forbidden("Only analysts and administrators can assign incidents.");
        }

        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var current = await connection.QuerySingleOrDefaultAsync<LockedRow>(
            new CommandDefinition(LockSql, new { Id = id }, transaction, cancellationToken: cancellationToken));
        if (current is null)
        {
            return IncidentActionResult.NotFound();
        }

        var assignee = await connection.QuerySingleOrDefaultAsync<AssigneeRow>(new CommandDefinition(
            EligibleAssigneeSql,
            new { Username = assigneeUsername },
            transaction,
            cancellationToken: cancellationToken));
        if (assignee is null)
        {
            return IncidentActionResult.Invalid(
                "assigneeUsername", "The assignee must be an active user with the ANALYST or ADMINISTRATOR role.");
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                AssignSql,
                new { AssigneeId = assignee.Id, Id = id },
                transaction,
                cancellationToken: cancellationToken));
        }
        catch (PostgresException exception) when (BusinessRuleSqlStates.Contains(exception.SqlState))
        {
            return IncidentActionResult.Conflict(exception.MessageText);
        }

        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                "INCIDENT_ASSIGNED",
                "incident",
                id.ToString(),
                reason,
                new { from = current.AssigneeUsername, to = assignee.Username }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return await ReadBackAsync(user, id, cancellationToken);
    }

    /// <summary>
    /// Moves the incident to another status. The database decides if the change is legal (migration 0003);
    /// this method decides who may ask for it.
    /// </summary>
    public async Task<IncidentActionResult> ChangeStatusAsync(
        CurrentUser user,
        long id,
        string toStatus,
        string? reason,
        string? resolution,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var current = await connection.QuerySingleOrDefaultAsync<LockedRow>(
            new CommandDefinition(LockSql, new { Id = id }, transaction, cancellationToken: cancellationToken));

        // Not found and "not yours to see" look the same, so the API never confirms that an incident exists.
        if (current is null || !(CanSeeAll(user) || current.RequesterId == user.Id))
        {
            return IncidentActionResult.NotFound();
        }

        if (!CanChangeStatus(user, current.RequesterId, toStatus))
        {
            return IncidentActionResult.Forbidden($"You are not allowed to move an incident to {toStatus}.");
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                ChangeStatusSql,
                new { ToStatus = toStatus, UserId = user.Id, Resolution = resolution, Id = id },
                transaction,
                cancellationToken: cancellationToken));
        }
        catch (PostgresException exception) when (BusinessRuleSqlStates.Contains(exception.SqlState))
        {
            // The status machine said no. The transaction is rolled back, so nothing was changed or audited.
            return IncidentActionResult.Conflict(exception.MessageText);
        }

        await auditService.RecordAsync(
            connection,
            transaction,
            new AuditEvent(
                user.Username,
                user.Id,
                "INCIDENT_STATUS_CHANGED",
                "incident",
                id.ToString(),
                reason ?? resolution,
                new { from = current.Status, to = toStatus }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return await ReadBackAsync(user, id, cancellationToken);
    }

    private async Task<IncidentActionResult> ReadBackAsync(CurrentUser user, long id, CancellationToken cancellationToken)
    {
        var incident = await GetAsync(user, id, cancellationToken)
            ?? throw new InvalidOperationException("The incident that was just changed could not be read back.");
        return IncidentActionResult.Ok(incident);
    }

    /// <summary>Analysts and administrators move incidents; the requester may also close or reopen their own.</summary>
    private static bool CanChangeStatus(CurrentUser user, Guid requesterId, string toStatus)
    {
        return toStatus is "CLOSED" or "REOPENED"
            ? user.IsInAnyRole(WorkRoles) || user.Id == requesterId
            : user.IsInAnyRole(WorkRoles);
    }

    private static bool CanSeeAll(CurrentUser user) => user.IsInAnyRole(SeeAllRoles);

    private static IncidentResponse ToResponse(IncidentRow row)
    {
        return new IncidentResponse(
            row.Id,
            $"INC-{row.Id:D6}",
            row.Title,
            row.Description,
            IncidentLevels.ToName(row.Impact),
            IncidentLevels.ToName(row.Urgency),
            IncidentLevels.ToPriorityName(row.Priority),
            row.Status,
            new UserRef(row.RequesterId, row.RequesterUsername),
            row.AssigneeId is null ? null : new UserRef(row.AssigneeId.Value, row.AssigneeUsername ?? string.Empty),
            row.Resolution,
            DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc),
            DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc),
            row.ResolvedAt is null ? null : DateTime.SpecifyKind(row.ResolvedAt.Value, DateTimeKind.Utc),
            row.ClosedAt is null ? null : DateTime.SpecifyKind(row.ClosedAt.Value, DateTimeKind.Utc),
            new SlaResponse(
                row.ResponseTargetMinutes,
                DateTime.SpecifyKind(row.ResponseDueAt, DateTimeKind.Utc),
                row.ResponseState,
                row.ResolutionTargetMinutes,
                DateTime.SpecifyKind(row.ResolutionDueAt, DateTimeKind.Utc),
                row.ResolutionState));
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

    internal sealed class LockedRow
    {
        public string Status { get; set; } = string.Empty;

        public Guid RequesterId { get; set; }

        public Guid? AssigneeId { get; set; }

        public string? AssigneeUsername { get; set; }
    }

    internal sealed class AssigneeRow
    {
        public Guid Id { get; set; }

        public string Username { get; set; } = string.Empty;
    }

    internal sealed class InsertedRow
    {
        public long Id { get; set; }

        public short Priority { get; set; }
    }

    internal sealed class IncidentRow
    {
        public long Id { get; set; }

        public string Title { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public short Impact { get; set; }

        public short Urgency { get; set; }

        public short Priority { get; set; }

        public string Status { get; set; } = string.Empty;

        public Guid RequesterId { get; set; }

        public string RequesterUsername { get; set; } = string.Empty;

        public Guid? AssigneeId { get; set; }

        public string? AssigneeUsername { get; set; }

        public string? Resolution { get; set; }

        public DateTime CreatedAt { get; set; }

        public DateTime UpdatedAt { get; set; }

        public DateTime? ResolvedAt { get; set; }

        public DateTime? ClosedAt { get; set; }

        public int ResponseTargetMinutes { get; set; }

        public DateTime ResponseDueAt { get; set; }

        public string ResponseState { get; set; } = string.Empty;

        public int ResolutionTargetMinutes { get; set; }

        public DateTime ResolutionDueAt { get; set; }

        public string ResolutionState { get; set; } = string.Empty;
    }
}
