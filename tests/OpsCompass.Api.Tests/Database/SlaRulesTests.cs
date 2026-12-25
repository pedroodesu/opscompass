using Npgsql;
using OpsCompass.Api.Database;

namespace OpsCompass.Api.Tests.Database;

/// <summary>Tests of the SLA rules that live in the database: policies, state functions, the clock and the view.</summary>
public class SlaRulesTests
{
    private const string Base = "timestamptz '2026-01-01 00:00:00+00'";

    [IntegrationTheory]
    [InlineData(null, 5, "ON_TRACK")]
    [InlineData(null, 12, "AT_RISK")]
    [InlineData(null, 15, "AT_RISK")]
    [InlineData(null, 16, "BREACHED")]
    [InlineData(10, 60, "MET")]
    [InlineData(15, 60, "MET")]
    [InlineData(20, 60, "BREACHED")]
    public async Task ResponseState_ForAFifteenMinuteTarget(int? respondedAfterMinutes, int nowAfterMinutes, string expected)
    {
        await using var database = await MigratedDatabaseAsync();

        var state = await TestDatabase.ScalarStringAsync(
            database.ConnectionString,
            $"SELECT sla_response_state({Base}, {At(respondedAfterMinutes)}, 15, {At(nowAfterMinutes)})");

        Assert.Equal(expected, state);
    }

    [IntegrationTheory]
    // Open and running: 240 minute target, at risk from 180.
    [InlineData("IN_PROGRESS", null, 0, null, 60, "ON_TRACK")]
    [InlineData("IN_PROGRESS", null, 0, null, 190, "AT_RISK")]
    [InlineData("IN_PROGRESS", null, 0, null, 240, "AT_RISK")]
    [InlineData("IN_PROGRESS", null, 0, null, 241, "BREACHED")]
    // Paused time (60 minutes) does not count.
    [InlineData("IN_PROGRESS", null, 3600, null, 300, "AT_RISK")]
    [InlineData("IN_PROGRESS", null, 3600, null, 301, "BREACHED")]
    // Waiting for the user: the clock is stopped, unless it was already over the target before stopping.
    [InlineData("PENDING", null, 0, 100, 150, "PAUSED")]
    [InlineData("PENDING", null, 0, 100, 5000, "PAUSED")]
    [InlineData("PENDING", null, 0, 250, 260, "BREACHED")]
    // Resolved or closed: the target was either met or not.
    [InlineData("RESOLVED", 200, 0, null, 999, "MET")]
    [InlineData("CLOSED", 300, 0, null, 999, "BREACHED")]
    [InlineData("RESOLVED", 300, 3600, null, 999, "MET")]
    [InlineData("REOPENED", 200, 0, null, 241, "BREACHED")]
    public async Task ResolutionState_ForAFourHourTarget(
        string status, int? resolvedAfterMinutes, int pausedSeconds, int? pendingAfterMinutes, int nowAfterMinutes, string expected)
    {
        await using var database = await MigratedDatabaseAsync();

        var state = await TestDatabase.ScalarStringAsync(
            database.ConnectionString,
            $"SELECT sla_resolution_state('{status}', {Base}, {At(resolvedAfterMinutes)}, {pausedSeconds}, " +
            $"{At(pendingAfterMinutes)}, 240, {At(nowAfterMinutes)})");

        Assert.Equal(expected, state);
    }

    [IntegrationTheory]
    [InlineData(1, 15, 240)]
    [InlineData(2, 30, 480)]
    [InlineData(3, 240, 1440)]
    [InlineData(4, 480, 4320)]
    public async Task Policies_AreSeededForEveryPriority(int priority, int response, int resolution)
    {
        await using var database = await MigratedDatabaseAsync();

        var count = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            $"SELECT count(*) FROM sla_policies WHERE priority = {priority} " +
            $"AND response_minutes = {response} AND resolution_minutes = {resolution}");

        Assert.Equal(1L, count);
    }

    [IntegrationTheory]
    [InlineData("INSERT INTO sla_policies VALUES (5, 10, 20)", "ck_sla_policies_priority")]
    [InlineData("INSERT INTO sla_policies VALUES (0, 10, 20)", "ck_sla_policies_priority")]
    [InlineData("UPDATE sla_policies SET response_minutes = 0 WHERE priority = 1", "ck_sla_policies_response")]
    [InlineData("UPDATE sla_policies SET resolution_minutes = 5 WHERE priority = 1", "ck_sla_policies_resolution")]
    public async Task Policies_RejectInvalidValues(string sql, string constraint)
    {
        await using var database = await MigratedDatabaseAsync();

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, sql));

        Assert.Equal("23514", exception.SqlState);
        Assert.Equal(constraint, exception.ConstraintName);
    }

    [IntegrationFact]
    public async Task FirstResponse_IsRecordedWhenTheIncidentLeavesNew()
    {
        await using var database = await MigratedDatabaseAsync();
        var (requester, analyst) = await CreateUsersAsync(database);
        var id = await CreateIncidentAsync(database, requester);
        Assert.Equal(0L, await CountAsync(database, $"id = {id} AND first_response_at IS NOT NULL"));

        await ChangeStatusAsync(database, id, analyst, "IN_PROGRESS");

        Assert.Equal(1L, await CountAsync(database, $"id = {id} AND first_response_at IS NOT NULL"));
    }

    [IntegrationFact]
    public async Task PendingTime_IsAddedToThePausedSeconds_WhenTheWorkResumes()
    {
        await using var database = await MigratedDatabaseAsync();
        var (requester, analyst) = await CreateUsersAsync(database);
        var id = await CreateIncidentAsync(database, requester);
        await ChangeStatusAsync(database, id, analyst, "IN_PROGRESS");

        await ChangeStatusAsync(database, id, analyst, "PENDING");
        Assert.Equal(1L, await CountAsync(database, $"id = {id} AND pending_since IS NOT NULL"));
        await TestDatabase.ExecuteAsync(database.ConnectionString, "SELECT pg_sleep(1.3)");
        await ChangeStatusAsync(database, id, analyst, "IN_PROGRESS");

        Assert.Equal(1L, await CountAsync(database, $"id = {id} AND pending_since IS NULL AND paused_seconds >= 1"));
    }

    [IntegrationFact]
    public async Task TimeSpentResolved_IsNotChargedToTheIncident_WhenItIsReopened()
    {
        await using var database = await MigratedDatabaseAsync();
        var (requester, analyst) = await CreateUsersAsync(database);
        var id = await CreateIncidentAsync(database, requester);
        await ChangeStatusAsync(database, id, analyst, "IN_PROGRESS");
        await ChangeStatusAsync(database, id, analyst, "RESOLVED");

        await TestDatabase.ExecuteAsync(database.ConnectionString, "SELECT pg_sleep(1.3)");
        await ChangeStatusAsync(database, id, analyst, "REOPENED");

        Assert.Equal(1L, await CountAsync(database, $"id = {id} AND paused_seconds >= 1"));
    }

    [IntegrationTheory]
    [InlineData("paused_seconds = 5")]
    [InlineData("first_response_at = now()")]
    [InlineData("pending_since = now()")]
    [InlineData("resolved_at = now()")]
    [InlineData("closed_at = now()")]
    public async Task ClockFields_CannotBeChangedByHand(string assignment)
    {
        await using var database = await MigratedDatabaseAsync();
        var (requester, _) = await CreateUsersAsync(database);
        var id = await CreateIncidentAsync(database, requester);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, $"UPDATE incidents SET {assignment} WHERE id = {id}"));

        Assert.Equal("OC003", exception.SqlState);
    }

    [IntegrationFact]
    public async Task NewIncident_CannotStartWithClockValues()
    {
        await using var database = await MigratedDatabaseAsync();
        var (requester, _) = await CreateUsersAsync(database);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(
                database.ConnectionString,
                "INSERT INTO incidents (title, description, impact, urgency, requester_id, paused_seconds) " +
                $"VALUES ('valid title', 'x', 1, 1, '{requester}', 5)"));

        Assert.Equal("OC003", exception.SqlState);
    }

    [IntegrationFact]
    public async Task View_ShowsAFreshIncidentOnTrack_AndAnOldOneBreached()
    {
        await using var database = await MigratedDatabaseAsync();
        var (requester, _) = await CreateUsersAsync(database);
        var fresh = await CreateIncidentAsync(database, requester); // HIGH / HIGH = P1: 15 and 240 minutes
        var old = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            "INSERT INTO incidents (title, description, impact, urgency, requester_id, created_at) " +
            $"VALUES ('old incident', 'x', 1, 1, '{requester}', now() - interval '3 days') RETURNING id");
        var recentLow = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            "INSERT INTO incidents (title, description, impact, urgency, requester_id, created_at) " +
            $"VALUES ('low priority', 'x', 3, 3, '{requester}', now() - interval '1 hour') RETURNING id");

        Assert.Equal("15|ON_TRACK|240|ON_TRACK", await SlaOfAsync(database, fresh));
        Assert.Equal("15|BREACHED|240|BREACHED", await SlaOfAsync(database, old));
        Assert.Equal("480|ON_TRACK|4320|ON_TRACK", await SlaOfAsync(database, recentLow));
    }

    [IntegrationFact]
    public async Task View_ShowsMetResponse_AndPausedResolution_ThroughTheLifecycle()
    {
        await using var database = await MigratedDatabaseAsync();
        var (requester, analyst) = await CreateUsersAsync(database);
        var id = await CreateIncidentAsync(database, requester);

        await ChangeStatusAsync(database, id, analyst, "IN_PROGRESS");
        Assert.Equal("15|MET|240|ON_TRACK", await SlaOfAsync(database, id));

        await ChangeStatusAsync(database, id, analyst, "PENDING");
        Assert.Equal("15|MET|240|PAUSED", await SlaOfAsync(database, id));

        await ChangeStatusAsync(database, id, analyst, "IN_PROGRESS");
        await ChangeStatusAsync(database, id, analyst, "RESOLVED");
        Assert.Equal("15|MET|240|MET", await SlaOfAsync(database, id));
    }

    private static string At(int? minutes) => minutes is null ? "NULL" : $"({Base} + interval '{minutes} minutes')";

    private static async Task<string> SlaOfAsync(TempDatabase database, long id)
    {
        return await TestDatabase.ScalarStringAsync(
            database.ConnectionString,
            "SELECT response_target_minutes || '|' || response_state || '|' || resolution_target_minutes || '|' || resolution_state " +
            $"FROM incident_sla WHERE incident_id = {id}");
    }

    private static async Task<long> CountAsync(TempDatabase database, string condition)
    {
        return await TestDatabase.ScalarLongAsync(database.ConnectionString, $"SELECT count(*) FROM incidents WHERE {condition}");
    }

    private static async Task<TempDatabase> MigratedDatabaseAsync()
    {
        var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        return database;
    }

    private static async Task<(Guid Requester, Guid Analyst)> CreateUsersAsync(TempDatabase database)
    {
        return (await CreateUserAsync(database, "req.user"), await CreateUserAsync(database, "ana.user"));
    }

    private static async Task<Guid> CreateUserAsync(TempDatabase database, string username)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO users (username, full_name, email, password_hash) " +
            $"VALUES ('{username}', 'Test User', '{username}@example.com', 'not-a-real-hash') RETURNING id",
            connection);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    private static Task<long> CreateIncidentAsync(TempDatabase database, Guid requester)
    {
        return TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            "INSERT INTO incidents (title, description, impact, urgency, requester_id) " +
            $"VALUES ('valid title', 'Something is broken', 1, 1, '{requester}') RETURNING id");
    }

    private static Task ChangeStatusAsync(TempDatabase database, long id, Guid assignee, string status)
    {
        return TestDatabase.ExecuteAsync(
            database.ConnectionString,
            $"UPDATE incidents SET status = '{status}', assignee_id = '{assignee}', resolution = 'Fixed it' WHERE id = {id}");
    }
}
