using Npgsql;
using OpsCompass.Api.Database;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Tests.Database;

public class DemoUserSeederTests
{
    private readonly Argon2PasswordHasher _hasher = new();

    [IntegrationFact]
    public async Task Seed_CreatesOneUserPerRole_WithTheDemoPassword()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);

        var created = DemoUserSeeder.Seed(database.ConnectionString, _hasher);

        Assert.Equal(5, created.Count);
        foreach (var user in DemoUserSeeder.Users)
        {
            var roleCodes = await ReadStringsAsync(
                database.ConnectionString,
                "SELECT r.code FROM user_roles ur JOIN users u ON u.id = ur.user_id " +
                $"JOIN roles r ON r.id = ur.role_id WHERE u.username = '{user.Username}'");
            Assert.Equal(new[] { user.RoleCode }, roleCodes);
        }

        var hash = (await ReadStringsAsync(
            database.ConnectionString,
            "SELECT password_hash FROM users WHERE username = 'analyst.demo'")).Single();
        Assert.True(_hasher.Verify(hash, DemoUserSeeder.DemoPassword));
        Assert.False(_hasher.Verify(hash, "wrong-password"));
    }

    [IntegrationFact]
    public async Task Seed_RunTwice_CreatesNothingNewAndKeepsExistingHashes()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);
        DemoUserSeeder.Seed(database.ConnectionString, _hasher);
        var before = await ReadStringsAsync(
            database.ConnectionString, "SELECT password_hash FROM users ORDER BY username");

        var second = DemoUserSeeder.Seed(database.ConnectionString, _hasher);
        var after = await ReadStringsAsync(
            database.ConnectionString, "SELECT password_hash FROM users ORDER BY username");

        Assert.Empty(second);
        Assert.Equal(before, after);
        Assert.Equal(5L, await TestDatabase.ScalarLongAsync(database.ConnectionString, "SELECT count(*) FROM users"));
    }

    [IntegrationFact]
    public async Task Seed_RecordsOneAuditEventPerCreatedUser_AndNothingWhenRunAgain()
    {
        await using var database = await TempDatabase.CreateAsync();
        DatabaseMigrator.Migrate(database.ConnectionString);

        DemoUserSeeder.Seed(database.ConnectionString, _hasher);
        DemoUserSeeder.Seed(database.ConnectionString, _hasher);

        var events = await TestDatabase.ScalarLongAsync(
            database.ConnectionString,
            "SELECT count(*) FROM audit_log WHERE actor_username = 'system' AND action = 'USER_CREATED' " +
            "AND entity_type = 'user' AND reason = 'demo user seeding'");
        Assert.Equal(5L, events);
    }

    [IntegrationFact]
    public async Task Seed_WithoutMigrations_FailsBecauseTheTablesDoNotExist()
    {
        await using var database = await TempDatabase.CreateAsync();

        var exception = Assert.Throws<PostgresException>(
            () => DemoUserSeeder.Seed(database.ConnectionString, _hasher));

        Assert.Equal("42P01", exception.SqlState); // undefined_table
    }

    [IntegrationFact]
    public async Task Startup_WithSeedingEnabled_CreatesTheDemoUsers()
    {
        await using var database = await TempDatabase.CreateAsync();
        await using var factory = new ApiFactory(database.ConnectionString, migrateOnStartup: true, seedDemoUsers: true);
        using var client = factory.CreateClient(); // starting the app runs migrations, then the seeder

        using var response = await client.GetAsync("/health/ready");
        var users = await TestDatabase.ScalarLongAsync(database.ConnectionString, "SELECT count(*) FROM users");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5L, users);
    }

    [Fact]
    public void Startup_WithSeedingEnabledInProduction_IsRefused()
    {
        using var factory = new ApiFactory(
            connectionString: null, migrateOnStartup: false, seedDemoUsers: true, environment: "Production");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("must not be enabled in Production", exception.ToString());
    }

    private static async Task<List<string>> ReadStringsAsync(string connectionString, string sql)
    {
        var values = new List<string>();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
