using Npgsql;
using OpsCompass.Api.Database;

namespace OpsCompass.Api.Tests.Database;

/// <summary>Tests of the incident rules that live in the database: priority matrix and status machine.</summary>
public class IncidentRulesTests
{
    // Steps that lead from NEW to each status. Every step is a legal change.
    private static readonly Dictionary<string, string[]> PathTo = new()
    {
        ["NEW"] = [],
        ["IN_PROGRESS"] = ["IN_PROGRESS"],
        ["PENDING"] = ["IN_PROGRESS", "PENDING"],
        ["RESOLVED"] = ["IN_PROGRESS", "RESOLVED"],
        ["REOPENED"] = ["IN_PROGRESS", "RESOLVED", "REOPENED"],
        ["CLOSED"] = ["IN_PROGRESS", "RESOLVED", "CLOSED"],
    };

    [IntegrationTheory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 2, 2)]
    [InlineData(1, 3, 3)]
    [InlineData(2, 1, 2)]
    [InlineData(2, 2, 3)]
    [InlineData(2, 3, 4)]
    [InlineData(3, 1, 3)]
    [InlineData(3, 2, 4)]
    [InlineData(3, 3, 4)]
    public async Task Priority_FollowsTheImpactUrgencyMatrix(int impact, int urgency, int expectedPriority)
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");

        var id = await CreateIncidentAsync(database, requester, impact, urgency);

        var priority = await TestDatabase.ScalarLongAsync(
            database.ConnectionString, $"SELECT priority FROM incidents WHERE id = {id}");
        Assert.Equal(expectedPriority, priority);
    }

    [IntegrationFact]
    public async Task Incident_CanGoThroughTheWholeLifecycle_AndTimestampsAreFilledIn()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");
        var analyst = await CreateUserAsync(database, "ana.user");
        var id = await CreateIncidentAsync(database, requester, 1, 1);

        foreach (var status in new[] { "IN_PROGRESS", "PENDING", "IN_PROGRESS", "RESOLVED", "REOPENED", "IN_PROGRESS", "RESOLVED", "CLOSED" })
        {
            await ChangeStatusAsync(database, id, analyst, status);
        }

        var state = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            $"SELECT count(*) FROM incidents WHERE id = {id} AND status = 'CLOSED' " +
            "AND resolved_at IS NOT NULL AND closed_at IS NOT NULL AND updated_at >= created_at");
        Assert.Equal(1L, state);
    }

    [IntegrationTheory]
    [InlineData("NEW", "RESOLVED")]
    [InlineData("NEW", "CLOSED")]
    [InlineData("NEW", "PENDING")]
    [InlineData("IN_PROGRESS", "CLOSED")]
    [InlineData("IN_PROGRESS", "REOPENED")]
    [InlineData("IN_PROGRESS", "NEW")]
    [InlineData("PENDING", "RESOLVED")]
    [InlineData("PENDING", "CLOSED")]
    [InlineData("RESOLVED", "IN_PROGRESS")]
    [InlineData("RESOLVED", "PENDING")]
    [InlineData("REOPENED", "RESOLVED")]
    [InlineData("REOPENED", "CLOSED")]
    public async Task StatusChange_ThatIsNotAllowed_IsRejected(string from, string to)
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");
        var analyst = await CreateUserAsync(database, "ana.user");
        var id = await CreateIncidentAsync(database, requester, 2, 2);
        foreach (var step in PathTo[from])
        {
            await ChangeStatusAsync(database, id, analyst, step);
        }

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => ChangeStatusAsync(database, id, analyst, to));

        Assert.Equal("OC002", exception.SqlState);
        Assert.Equal(
            1L,
            await TestDatabase.ScalarLongAsync(
                database.ConnectionString, $"SELECT count(*) FROM incidents WHERE id = {id} AND status = '{from}'"));
    }

    [IntegrationFact]
    public async Task ClosedIncident_CannotBeChangedInAnyWay()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");
        var analyst = await CreateUserAsync(database, "ana.user");
        var id = await CreateIncidentAsync(database, requester, 2, 2);
        foreach (var step in PathTo["CLOSED"])
        {
            await ChangeStatusAsync(database, id, analyst, step);
        }

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(
                database.ConnectionString, $"UPDATE incidents SET title = 'a new title' WHERE id = {id}"));

        Assert.Equal("OC001", exception.SqlState);
    }

    [IntegrationFact]
    public async Task Requester_CannotBeChanged()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");
        var other = await CreateUserAsync(database, "other.user");
        var id = await CreateIncidentAsync(database, requester, 2, 2);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(
                database.ConnectionString, $"UPDATE incidents SET requester_id = '{other}' WHERE id = {id}"));

        Assert.Equal("OC003", exception.SqlState);
    }

    [IntegrationFact]
    public async Task NewIncident_MustStartAsNew()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(
                database.ConnectionString,
                "INSERT INTO incidents (title, description, impact, urgency, requester_id, status) " +
                $"VALUES ('closed already', 'x', 1, 1, '{requester}', 'CLOSED')"));

        Assert.Equal("OC002", exception.SqlState);
    }

    [IntegrationFact]
    public async Task InProgress_RequiresAnAssignee()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");
        var id = await CreateIncidentAsync(database, requester, 2, 2);

        await AssertViolationAsync(
            database,
            $"UPDATE incidents SET status = 'IN_PROGRESS' WHERE id = {id}",
            "23514",
            "ck_incidents_assignee_required");
    }

    [IntegrationFact]
    public async Task Resolved_RequiresAResolutionText()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");
        var analyst = await CreateUserAsync(database, "ana.user");
        var id = await CreateIncidentAsync(database, requester, 2, 2);
        await ChangeStatusAsync(database, id, analyst, "IN_PROGRESS");

        await AssertViolationAsync(
            database,
            $"UPDATE incidents SET status = 'RESOLVED', resolution = '   ' WHERE id = {id}",
            "23514",
            "ck_incidents_resolution_required");
    }

    [IntegrationTheory]
    [InlineData(0, 1, "ck_incidents_impact_range")]
    [InlineData(4, 1, "ck_incidents_impact_range")]
    [InlineData(1, 0, "ck_incidents_urgency_range")]
    [InlineData(1, 4, "ck_incidents_urgency_range")]
    public async Task ImpactAndUrgency_MustBeBetweenOneAndThree(int impact, int urgency, string constraint)
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");

        await AssertViolationAsync(
            database,
            "INSERT INTO incidents (title, description, impact, urgency, requester_id) " +
            $"VALUES ('valid title', 'x', {impact}, {urgency}, '{requester}')",
            "23514",
            constraint);
    }

    [IntegrationFact]
    public async Task Title_MustHaveAtLeastThreeCharacters()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");

        await AssertViolationAsync(
            database,
            $"INSERT INTO incidents (title, description, impact, urgency, requester_id) VALUES ('ab', 'x', 1, 1, '{requester}')",
            "23514",
            "ck_incidents_title");
    }

    [IntegrationFact]
    public async Task Priority_CannotBeSetByHand()
    {
        await using var database = await MigratedDatabaseAsync();
        var requester = await CreateUserAsync(database, "req.user");

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(
                database.ConnectionString,
                "INSERT INTO incidents (title, description, impact, urgency, priority, requester_id) " +
                $"VALUES ('valid title', 'x', 3, 3, 1, '{requester}')"));

        Assert.Equal("428C9", exception.SqlState); // generated_always
    }

    [IntegrationFact]
    public async Task Incident_RequiresAnExistingRequester()
    {
        await using var database = await MigratedDatabaseAsync();

        await AssertViolationAsync(
            database,
            "INSERT INTO incidents (title, description, impact, urgency, requester_id) " +
            "VALUES ('valid title', 'x', 1, 1, gen_random_uuid())",
            "23503",
            "fk_incidents_requester");
    }

    private static async Task<TempDatabase> MigratedDatabaseAsync()
    {
        var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        return database;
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

    private static async Task<long> CreateIncidentAsync(TempDatabase database, Guid requester, int impact, int urgency)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO incidents (title, description, impact, urgency, requester_id) " +
            $"VALUES ('valid title', 'Something is broken', {impact}, {urgency}, '{requester}') RETURNING id",
            connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static Task ChangeStatusAsync(TempDatabase database, long id, Guid assignee, string status)
    {
        return TestDatabase.ExecuteAsync(
            database.ConnectionString,
            $"UPDATE incidents SET status = '{status}', assignee_id = '{assignee}', resolution = 'Fixed it' WHERE id = {id}");
    }

    private static async Task AssertViolationAsync(TempDatabase database, string sql, string sqlState, string constraintName)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => TestDatabase.ExecuteAsync(database.ConnectionString, sql));

        Assert.Equal(sqlState, exception.SqlState);
        Assert.Equal(constraintName, exception.ConstraintName);
    }
}
