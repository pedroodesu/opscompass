using Npgsql;
using OpsCompass.Api.Database;

namespace OpsCompass.Api.Tests.Database;

/// <summary>Tests of the change rules that live in the database: status machine and segregation of duties.</summary>
public class ChangeRulesTests
{
    [IntegrationFact]
    public async Task Change_CanGoThroughTheWholeLifecycle_WhenSomeoneElseApproves()
    {
        await using var database = await ChangeInPendingApprovalAsync();

        await ExecuteAsync(database, $"UPDATE change_requests SET status = 'APPROVED', decided_by = {User("apr.user")}");
        foreach (var status in new[] { "SCHEDULED", "IMPLEMENTING", "COMPLETED" })
        {
            await ExecuteAsync(database, $"UPDATE change_requests SET status = '{status}'");
        }

        var count = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            "SELECT count(*) FROM change_requests WHERE status = 'COMPLETED' AND decided_at IS NOT NULL");
        Assert.Equal(1L, count);
    }

    [IntegrationTheory]
    [InlineData("APPROVED")]
    [InlineData("REJECTED")]
    public async Task Requester_CanNeverDecideOnTheirOwnChange(string decision)
    {
        await using var database = await ChangeInPendingApprovalAsync();

        var error = await RejectedAsync(
            database, $"UPDATE change_requests SET status = '{decision}', decided_by = {User("req.user")}");

        Assert.Equal("23514", error.SqlState);
        Assert.Equal("ck_changes_no_self_approval", error.ConstraintName);
    }

    [IntegrationFact]
    public async Task Approval_WithoutAnApprover_IsRejected()
    {
        await using var database = await ChangeInPendingApprovalAsync();

        var error = await RejectedAsync(database, "UPDATE change_requests SET status = 'APPROVED'");

        Assert.Equal("ck_changes_decision_required", error.ConstraintName);
    }

    [IntegrationTheory]
    [InlineData("UPDATE change_requests SET status = 'SCHEDULED'", "OC002")]
    [InlineData("UPDATE change_requests SET title = 'Something else'", "OC003")]
    [InlineData("UPDATE change_requests SET requester_id = (SELECT id FROM users WHERE username = 'apr.user')", "OC003")]
    [InlineData("UPDATE change_requests SET decided_by = (SELECT id FROM users WHERE username = 'apr.user')", "OC003")]
    public async Task ForbiddenUpdate_IsRejected(string sql, string sqlState)
    {
        await using var database = await ChangeInPendingApprovalAsync();

        var error = await RejectedAsync(database, sql);

        Assert.Equal(sqlState, error.SqlState);
    }

    [IntegrationFact]
    public async Task CancelledChange_CannotBeChanged()
    {
        await using var database = await ChangeInPendingApprovalAsync();
        await ExecuteAsync(database, "UPDATE change_requests SET status = 'CANCELLED'");

        var error = await RejectedAsync(database, "UPDATE change_requests SET status = 'DRAFT'");

        Assert.Equal("OC001", error.SqlState);
    }

    [IntegrationFact]
    public async Task NewChange_CannotStartApproved()
    {
        await using var database = await ChangeInPendingApprovalAsync();

        var error = await RejectedAsync(
            database,
            "INSERT INTO change_requests (title, description, change_type, requester_id, status) " +
            $"VALUES ('Shortcut', 'Skips approval', 'NORMAL', {User("req.user")}, 'APPROVED')");

        Assert.Equal("OC002", error.SqlState);
    }

    private static string User(string username) => $"(SELECT id FROM users WHERE username = '{username}')";

    private static async Task<TempDatabase> ChangeInPendingApprovalAsync()
    {
        var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        await ExecuteAsync(
            database,
            "INSERT INTO users (username, email, full_name, password_hash) VALUES " +
            "('req.user', 'req@example.com', 'Requester', 'x'), ('apr.user', 'apr@example.com', 'Approver', 'x')");
        await ExecuteAsync(
            database,
            "INSERT INTO change_requests (title, description, change_type, requester_id) " +
            $"VALUES ('Upgrade the database', 'Minor version upgrade', 'NORMAL', {User("req.user")})");
        await ExecuteAsync(database, "UPDATE change_requests SET status = 'SUBMITTED'");
        await ExecuteAsync(database, "UPDATE change_requests SET status = 'PENDING_APPROVAL'");
        return database;
    }

    private static Task ExecuteAsync(TempDatabase database, string sql) =>
        TestDatabase.ExecuteAsync(database.ConnectionString, sql);

    private static Task<PostgresException> RejectedAsync(TempDatabase database, string sql) =>
        Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, sql));
}
