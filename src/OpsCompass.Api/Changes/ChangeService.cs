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

    private const string SelectSql =
        "SELECT c.id AS Id, c.title AS Title, c.description AS Description, c.change_type AS Type, " +
        "c.status AS Status, c.requester_id AS RequesterId, rq.username AS RequesterUsername, " +
        "c.decided_by AS DecidedById, d.username AS DecidedByUsername, c.decided_at AS DecidedAt, " +
        "c.created_at AS CreatedAt, c.updated_at AS UpdatedAt " +
        "FROM change_requests c JOIN users rq ON rq.id = c.requester_id " +
        "LEFT JOIN users d ON d.id = c.decided_by ";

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
            DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc));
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
    }
}
