using System.Data;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace OpsCompass.Api.Audit;

/// <summary>
/// One audit event. Who: actor. What: action, entity and details. Why: reason.
/// When is filled in by the database (occurred_at).
/// </summary>
public sealed record AuditEvent(
    string ActorUsername,
    Guid? ActorId,
    string Action,
    string? EntityType = null,
    string? EntityId = null,
    string? Reason = null,
    object? Details = null);

/// <summary>Writes and reads the append-only audit trail (table audit_log, see migration 0002).</summary>
public sealed class AuditService(IConfiguration configuration)
{
    private const string InsertSql =
        "INSERT INTO audit_log (actor_id, actor_username, action, entity_type, entity_id, reason, details) " +
        "VALUES (@ActorId, @ActorUsername, @Action, @EntityType, @EntityId, @Reason, CAST(@Details AS jsonb))";

    private const string ListSql =
        "SELECT id AS Id, occurred_at AS OccurredAt, actor_id AS ActorId, actor_username AS ActorUsername, " +
        "action AS Action, entity_type AS EntityType, entity_id AS EntityId, reason AS Reason, " +
        "details::text AS Details FROM audit_log ORDER BY id DESC LIMIT @limit";

    /// <summary>Records an event. If this fails the caller fails too: no action goes without a trace.</summary>
    public async Task RecordAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await RecordAsync(connection, null, auditEvent, cancellationToken);
    }

    /// <summary>
    /// Records an event inside the caller's transaction, so a change and its audit event are saved together
    /// or not at all.
    /// </summary>
    public async Task RecordAsync(
        IDbConnection connection,
        IDbTransaction? transaction,
        AuditEvent auditEvent,
        CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(new CommandDefinition(
            InsertSql,
            new
            {
                auditEvent.ActorId,
                ActorUsername = Truncate(auditEvent.ActorUsername, 200),
                auditEvent.Action,
                auditEvent.EntityType,
                auditEvent.EntityId,
                Reason = Truncate(auditEvent.Reason, 500),
                Details = auditEvent.Details is null ? null : JsonSerializer.Serialize(auditEvent.Details),
            },
            transaction,
            cancellationToken: cancellationToken));
    }

    /// <summary>The most recent events, newest first.</summary>
    public async Task<IReadOnlyList<AuditEntry>> ListRecentAsync(int limit, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);

        var rows = await connection.QueryAsync<AuditRow>(
            new CommandDefinition(ListSql, new { limit }, cancellationToken: cancellationToken));

        return rows
            .Select(row => new AuditEntry(
                row.Id,
                DateTime.SpecifyKind(row.OccurredAt, DateTimeKind.Utc),
                row.ActorId,
                row.ActorUsername,
                row.Action,
                row.EntityType,
                row.EntityId,
                row.Reason,
                row.Details is null ? null : JsonSerializer.Deserialize<JsonElement>(row.Details)))
            .ToList();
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

    private static string? Truncate(string? value, int maxLength)
    {
        return value is null || value.Length <= maxLength ? value : value[..maxLength];
    }

    internal sealed class AuditRow
    {
        public long Id { get; set; }

        public DateTime OccurredAt { get; set; }

        public Guid? ActorId { get; set; }

        public string ActorUsername { get; set; } = string.Empty;

        public string Action { get; set; } = string.Empty;

        public string? EntityType { get; set; }

        public string? EntityId { get; set; }

        public string? Reason { get; set; }

        public string? Details { get; set; }
    }
}

public sealed record AuditEntry(
    long Id,
    DateTime OccurredAtUtc,
    Guid? ActorId,
    string ActorUsername,
    string Action,
    string? EntityType,
    string? EntityId,
    string? Reason,
    JsonElement? Details);
