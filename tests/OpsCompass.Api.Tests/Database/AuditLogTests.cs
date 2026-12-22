using Npgsql;
using OpsCompass.Api.Database;

namespace OpsCompass.Api.Tests.Database;

/// <summary>Tests of the audit_log table itself: it is append-only and validates what it stores.</summary>
public class AuditLogTests
{
    private const string InsertEvent =
        "INSERT INTO audit_log (actor_username, action, reason) VALUES ('ana.silva', 'LOGIN_SUCCEEDED', NULL)";

    [IntegrationFact]
    public async Task AuditLog_AcceptsAnEvent_AndFillsInTheTimeAndId()
    {
        await using var database = await MigratedDatabaseAsync();

        await TestDatabase.ExecuteAsync(database.ConnectionString, InsertEvent);

        var complete = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            "SELECT count(*) FROM audit_log WHERE id IS NOT NULL AND occurred_at <= now()");
        Assert.Equal(1L, complete);
    }

    [IntegrationFact]
    public async Task AuditLog_RejectsUpdate_AndKeepsTheRowUntouched()
    {
        await using var database = await MigratedDatabaseAsync();
        await TestDatabase.ExecuteAsync(database.ConnectionString, InsertEvent);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, "UPDATE audit_log SET reason = 'tampered'"));

        Assert.Equal("P0001", exception.SqlState);
        Assert.Contains("append-only", exception.MessageText);
        Assert.Equal(
            1L,
            await TestDatabase.ScalarLongAsync(database.ConnectionString, "SELECT count(*) FROM audit_log WHERE reason IS NULL"));
    }

    [IntegrationFact]
    public async Task AuditLog_RejectsDelete_AndKeepsTheRow()
    {
        await using var database = await MigratedDatabaseAsync();
        await TestDatabase.ExecuteAsync(database.ConnectionString, InsertEvent);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, "DELETE FROM audit_log"));

        Assert.Equal("P0001", exception.SqlState);
        Assert.Contains("append-only", exception.MessageText);
        Assert.Equal(1L, await TestDatabase.ScalarLongAsync(database.ConnectionString, "SELECT count(*) FROM audit_log"));
    }

    [IntegrationFact]
    public async Task AuditLog_RejectsTruncate_AndKeepsTheRow()
    {
        await using var database = await MigratedDatabaseAsync();
        await TestDatabase.ExecuteAsync(database.ConnectionString, InsertEvent);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, "TRUNCATE audit_log"));

        Assert.Equal("P0001", exception.SqlState);
        Assert.Equal(1L, await TestDatabase.ScalarLongAsync(database.ConnectionString, "SELECT count(*) FROM audit_log"));
    }

    [IntegrationFact]
    public async Task AuditLog_RejectsAnActionThatIsNotUpperSnakeCase()
    {
        await using var database = await MigratedDatabaseAsync();

        await AssertViolationAsync(
            database,
            "INSERT INTO audit_log (actor_username, action) VALUES ('ana.silva', 'login done')",
            "23514",
            "ck_audit_log_action_format");
    }

    [IntegrationFact]
    public async Task AuditLog_RejectsAnUnknownActor()
    {
        await using var database = await MigratedDatabaseAsync();

        await AssertViolationAsync(
            database,
            "INSERT INTO audit_log (actor_id, actor_username, action) VALUES (gen_random_uuid(), 'ghost', 'LOGIN_SUCCEEDED')",
            "23503",
            "fk_audit_log_actor");
    }

    [IntegrationFact]
    public async Task AuditLog_RejectsAnEntityTypeWithoutAnEntityId()
    {
        await using var database = await MigratedDatabaseAsync();

        await AssertViolationAsync(
            database,
            "INSERT INTO audit_log (actor_username, action, entity_type) VALUES ('ana.silva', 'USER_CREATED', 'user')",
            "23514",
            "ck_audit_log_entity_pair");
    }

    [IntegrationFact]
    public async Task AuditLog_RejectsAnActorNameThatIsTooLong()
    {
        await using var database = await MigratedDatabaseAsync();

        await AssertViolationAsync(
            database,
            "INSERT INTO audit_log (actor_username, action) VALUES (repeat('x', 201), 'LOGIN_FAILED')",
            "23514",
            "ck_audit_log_actor_username");
    }

    private static async Task<TempDatabase> MigratedDatabaseAsync()
    {
        var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        return database;
    }

    private static async Task AssertViolationAsync(TempDatabase database, string sql, string sqlState, string constraintName)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, sql));

        Assert.Equal(sqlState, exception.SqlState);
        Assert.Equal(constraintName, exception.ConstraintName);
    }
}
