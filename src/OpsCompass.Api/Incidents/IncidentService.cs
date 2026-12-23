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

    private const string InsertSql =
        "INSERT INTO incidents (title, description, impact, urgency, requester_id) " +
        "VALUES (@Title, @Description, @Impact, @Urgency, @RequesterId) " +
        "RETURNING id AS Id, priority AS Priority";

    private const string SelectSql =
        "SELECT i.id AS Id, i.title AS Title, i.description AS Description, i.impact AS Impact, " +
        "i.urgency AS Urgency, i.priority AS Priority, i.status AS Status, " +
        "i.requester_id AS RequesterId, rq.username AS RequesterUsername, " +
        "i.assignee_id AS AssigneeId, asg.username AS AssigneeUsername, i.resolution AS Resolution, " +
        "i.created_at AS CreatedAt, i.updated_at AS UpdatedAt, i.resolved_at AS ResolvedAt, i.closed_at AS ClosedAt " +
        "FROM incidents i JOIN users rq ON rq.id = i.requester_id " +
        "LEFT JOIN users asg ON asg.id = i.assignee_id ";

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
        int limit,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var rows = await connection.QueryAsync<IncidentRow>(new CommandDefinition(
            SelectSql + "WHERE " + VisibilityFilter + " AND (@Status IS NULL OR i.status = @Status) " +
            "ORDER BY i.id DESC LIMIT @Limit",
            new { SeeAll = CanSeeAll(user), UserId = user.Id, Status = status, Limit = limit },
            cancellationToken: cancellationToken));

        return rows.Select(ToResponse).ToList();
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
            row.ClosedAt is null ? null : DateTime.SpecifyKind(row.ClosedAt.Value, DateTimeKind.Utc));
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
    }
}
