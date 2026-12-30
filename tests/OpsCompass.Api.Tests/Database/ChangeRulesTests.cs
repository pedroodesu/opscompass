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
        await ExecuteAsync(database, ScheduleSql("1 day"));
        foreach (var status in new[] { "IMPLEMENTING", "COMPLETED" })
        {
            await ExecuteAsync(database, $"UPDATE change_requests SET status = '{status}'");
        }

        var count = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            "SELECT count(*) FROM change_requests WHERE status = 'COMPLETED' AND decided_at IS NOT NULL " +
            "AND started_at IS NOT NULL AND finished_at IS NOT NULL");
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

    [IntegrationTheory]
    [InlineData("", 0, "LOW")]
    [InlineData("PRODUCTION_IMPACT", 25, "LOW")]
    [InlineData("PRODUCTION_IMPACT,SENSITIVE_DATA", 35, "MEDIUM")]
    [InlineData("PRODUCTION_IMPACT,NO_ROLLBACK,SENSITIVE_DATA", 60, "HIGH")]
    public async Task RiskScore_IsComputedByTheDatabase(string yes, int score, string level)
    {
        await using var database = await DraftChangeAsync();

        await AssessAsync(database, Answers(yes.Split(',')));

        Assert.Equal(1L, await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            $"SELECT count(*) FROM change_risk_assessments WHERE score = {score} AND risk_level = '{level}'"));
    }

    [IntegrationTheory]
    [InlineData("'{}'")]
    [InlineData("'[]'")]
    [InlineData("jsonb_set(ANSWERS, '{DOWNTIME}', '\"yes\"')")]
    [InlineData("jsonb_set(ANSWERS, '{EXTRA}', 'true')")]
    public async Task InvalidAnswers_AreRejected(string expression)
    {
        await using var database = await DraftChangeAsync();
        var value = expression.Replace("ANSWERS", $"'{Answers()}'::jsonb", StringComparison.Ordinal);

        var error = await RejectedAsync(database, AssessSql(value));

        Assert.Equal("OC004", error.SqlState);
    }

    [IntegrationFact]
    public async Task Change_CannotBeSubmittedWithoutARiskAssessment()
    {
        await using var database = await DraftChangeAsync();

        var error = await RejectedAsync(database, "UPDATE change_requests SET status = 'SUBMITTED'");

        Assert.Equal("OC002", error.SqlState);
    }

    [IntegrationTheory]
    [InlineData("UPDATE change_risk_assessments SET answers = answers")]
    [InlineData("DELETE FROM change_risk_assessments")]
    public async Task Assessment_IsFrozenAfterDraft(string sql)
    {
        await using var database = await ChangeInPendingApprovalAsync();

        var error = await RejectedAsync(database, sql);

        Assert.Equal("OC002", error.SqlState);
    }

    [IntegrationTheory]
    [InlineData("other.user", "true")]
    [InlineData("apr.user", "false")]
    public async Task Decision_ByAnyoneWhoIsNotAnActiveApprover_IsRejected(string username, string active)
    {
        await using var database = await ChangeInPendingApprovalAsync();
        await ExecuteAsync(database, $"UPDATE users SET is_active = {active} WHERE username = '{username}'");

        var error = await RejectedAsync(
            database, $"UPDATE change_requests SET status = 'APPROVED', decided_by = {User(username)}");

        Assert.Equal("OC005", error.SqlState);
    }

    [IntegrationFact]
    public async Task Schedule_InThePast_IsRejected()
    {
        await using var database = await ApprovedChangeAsync();

        var error = await RejectedAsync(database, ScheduleSql("-1 day"));

        Assert.Equal("OC006", error.SqlState);
    }

    [IntegrationFact]
    public async Task Schedule_WithoutAWindow_IsRejected()
    {
        await using var database = await ApprovedChangeAsync();

        var error = await RejectedAsync(database, "UPDATE change_requests SET status = 'SCHEDULED'");

        Assert.Equal("ck_changes_window_required", error.ConstraintName);
    }

    [IntegrationTheory]
    [InlineData("UPDATE change_requests SET scheduled_start = scheduled_start + interval '1 hour'")]
    [InlineData("UPDATE change_requests SET started_at = now()")]
    public async Task WindowAndImplementationTimes_CannotBeRewritten(string sql)
    {
        await using var database = await ApprovedChangeAsync();
        await ExecuteAsync(database, ScheduleSql("1 day"));

        var error = await RejectedAsync(database, sql);

        Assert.Equal("OC003", error.SqlState);
    }

    private static string ScheduleSql(string fromNow) =>
        "UPDATE change_requests SET status = 'SCHEDULED', " +
        $"scheduled_start = now() + interval '{fromNow}', scheduled_end = now() + interval '{fromNow}' + interval '1 hour'";

    private static async Task<TempDatabase> ApprovedChangeAsync()
    {
        var database = await ChangeInPendingApprovalAsync();
        await ExecuteAsync(database, $"UPDATE change_requests SET status = 'APPROVED', decided_by = {User("apr.user")}");
        return database;
    }

    private static string Answers(params string[] yes)
    {
        string[] codes = ["PRODUCTION_IMPACT", "DOWNTIME", "NO_ROLLBACK", "NOT_TESTED", "SENSITIVE_DATA", "BUSINESS_HOURS"];
        return System.Text.Json.JsonSerializer.Serialize(
            codes.ToDictionary(code => code, code => yes.Contains(code)));
    }

    private static string AssessSql(string answers) =>
        "INSERT INTO change_risk_assessments (change_id, answers, assessed_by) " +
        $"SELECT id, {answers}, requester_id FROM change_requests";

    private static Task AssessAsync(TempDatabase database, string answers) =>
        ExecuteAsync(database, AssessSql($"'{answers}'"));

    private static string User(string username) => $"(SELECT id FROM users WHERE username = '{username}')";

    private static async Task<TempDatabase> ChangeInPendingApprovalAsync()
    {
        var database = await DraftChangeAsync();
        await AssessAsync(database, Answers());
        await ExecuteAsync(database, "UPDATE change_requests SET status = 'SUBMITTED'");
        await ExecuteAsync(database, "UPDATE change_requests SET status = 'PENDING_APPROVAL'");
        return database;
    }

    private static async Task<TempDatabase> DraftChangeAsync()
    {
        var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        await ExecuteAsync(
            database,
            "INSERT INTO users (username, email, full_name, password_hash) VALUES " +
            "('req.user', 'req@example.com', 'Requester', 'x'), ('apr.user', 'apr@example.com', 'Approver', 'x'), " +
            "('other.user', 'other@example.com', 'Not an approver', 'x')");
        await ExecuteAsync(
            database,
            "INSERT INTO user_roles (user_id, role_id) SELECT u.id, r.id FROM users u CROSS JOIN roles r " +
            "WHERE u.username IN ('req.user', 'apr.user') AND r.code = 'APPROVER'");
        await ExecuteAsync(
            database,
            "INSERT INTO change_requests (title, description, change_type, requester_id) " +
            $"VALUES ('Upgrade the database', 'Minor version upgrade', 'NORMAL', {User("req.user")})");
        return database;
    }

    private static Task ExecuteAsync(TempDatabase database, string sql) =>
        TestDatabase.ExecuteAsync(database.ConnectionString, sql);

    private static Task<PostgresException> RejectedAsync(TempDatabase database, string sql) =>
        Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(database, sql));
}
