using Npgsql;
using OpsCompass.Api.Database;

namespace OpsCompass.Api.Tests.Database;

public class MigrationTests
{
    [Fact]
    public void Migrate_WhenDatabaseIsUnreachable_Throws()
    {
        const string unreachable = "Host=127.0.0.1;Port=1;Database=opscompass;Username=nobody;Password=nobody;Timeout=2";

        Assert.ThrowsAny<Exception>(() => DatabaseMigrator.Migrate(unreachable));
    }

    [IntegrationFact]
    public async Task Migrate_OnNewDatabase_AppliesScripts_AndRunningAgainAppliesNone()
    {
        await using var database = await TempDatabase.CreateAsync();

        var first = DatabaseMigrator.Migrate(database.ConnectionString);
        var second = DatabaseMigrator.Migrate(database.ConnectionString);

        Assert.Contains(first, name => name.EndsWith("0001_create_roles_and_users.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0002_create_audit_log.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0003_create_incidents.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0004_add_incident_sla.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0005_create_change_requests.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0006_add_change_risk_assessment.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0007_require_cab_approver.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0008_add_change_schedule.sql", StringComparison.Ordinal));
        Assert.Contains(first, name => name.EndsWith("0009_add_operational_indicators.sql", StringComparison.Ordinal));
        Assert.Empty(second);
    }

    [IntegrationFact]
    public async Task Migrate_SeedsTheFiveRoles()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);

        var count = await TestDatabase.ScalarLongAsync(database.ConnectionString, "SELECT count(*) FROM roles");

        Assert.Equal(5L, count);
    }

    [IntegrationFact]
    public async Task Users_RejectUppercaseUsername()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);

        await AssertViolationAsync(
            () => InsertUserAsync(database.ConnectionString, "Bob", "bob@example.com"),
            "23514",
            "ck_users_username_format");
    }

    [IntegrationFact]
    public async Task Users_RejectDuplicateUsername()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        await InsertUserAsync(database.ConnectionString, "ana.silva", "ana@example.com");

        await AssertViolationAsync(
            () => InsertUserAsync(database.ConnectionString, "ana.silva", "other@example.com"),
            "23505",
            "uq_users_username");
    }

    [IntegrationFact]
    public async Task Users_RejectUppercaseEmail()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);

        await AssertViolationAsync(
            () => InsertUserAsync(database.ConnectionString, "carl", "Carl@Example.com"),
            "23514",
            "ck_users_email_lowercase");
    }

    [IntegrationFact]
    public async Task Users_RejectMalformedEmail()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);

        await AssertViolationAsync(
            () => InsertUserAsync(database.ConnectionString, "dave", "not-an-email"),
            "23514",
            "ck_users_email_format");
    }

    [IntegrationFact]
    public async Task UserRoles_RejectUnknownRole()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        await InsertUserAsync(database.ConnectionString, "ana.silva", "ana@example.com");

        await AssertViolationAsync(
            () => TestDatabase.ExecuteAsync(
                database.ConnectionString,
                "INSERT INTO user_roles (user_id, role_id) SELECT id, 99 FROM users WHERE username = 'ana.silva'"),
            "23503",
            "fk_user_roles_role");
    }

    [IntegrationFact]
    public async Task Users_CannotBeDeletedWhileTheyHaveRoles()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        await InsertUserAsync(database.ConnectionString, "ana.silva", "ana@example.com");
        await TestDatabase.ExecuteAsync(
            database.ConnectionString,
            "INSERT INTO user_roles (user_id, role_id) SELECT id, 1 FROM users WHERE username = 'ana.silva'");

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, "DELETE FROM users WHERE username = 'ana.silva'"));

        Assert.Equal("fk_user_roles_user", exception.ConstraintName);
        // ON DELETE RESTRICT is reported as 23001 (restrict_violation) or 23503 (foreign_key_violation),
        // depending on the PostgreSQL version.
        Assert.Contains(exception.SqlState, new[] { "23001", "23503" });
    }

    private static async Task InsertUserAsync(string connectionString, string username, string email)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO users (username, full_name, email, password_hash) " +
            "VALUES (@username, 'Test User', @email, 'not-a-real-hash')",
            connection);
        command.Parameters.AddWithValue("username", username);
        command.Parameters.AddWithValue("email", email);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task AssertViolationAsync(Func<Task> action, string sqlState, string constraintName)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(action);

        Assert.Equal(sqlState, exception.SqlState);
        Assert.Equal(constraintName, exception.ConstraintName);
    }
}
