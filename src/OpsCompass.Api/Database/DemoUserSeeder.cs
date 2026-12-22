using Npgsql;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Database;

/// <summary>
/// Creates one demonstration user per role so the project can be explored right after cloning.
/// It only runs when Database:SeedDemoUsers is true, and never in Production. Users that already exist
/// are left untouched (their password is never overwritten), so it is safe to run repeatedly.
/// The demo password is public (it is in the README): never use these accounts for real data.
/// </summary>
public static class DemoUserSeeder
{
    public const string DemoPassword = "OpsCompass#Demo1";

    public static readonly IReadOnlyList<DemoUser> Users =
    [
        new("requester.demo", "Demo Requester", "requester.demo@opscompass.example", "REQUESTER"),
        new("analyst.demo", "Demo Analyst", "analyst.demo@opscompass.example", "ANALYST"),
        new("approver.demo", "Demo Approver", "approver.demo@opscompass.example", "APPROVER"),
        new("auditor.demo", "Demo Auditor", "auditor.demo@opscompass.example", "AUDITOR"),
        new("admin.demo", "Demo Administrator", "admin.demo@opscompass.example", "ADMINISTRATOR"),
    ];

    /// <summary>Creates the missing demo users and returns the usernames that were created.</summary>
    public static IReadOnlyList<string> Seed(string connectionString, IPasswordHasher passwordHasher)
    {
        var created = new List<string>();

        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();

        foreach (var user in Users)
        {
            using (var exists = new NpgsqlCommand("SELECT 1 FROM users WHERE username = @username", connection))
            {
                exists.Parameters.AddWithValue("username", user.Username);
                if (exists.ExecuteScalar() is not null)
                {
                    continue;
                }
            }

            // Hash only for users that are really created: hashing is intentionally slow.
            var passwordHash = passwordHasher.Hash(DemoPassword);

            using var transaction = connection.BeginTransaction();

            using (var insertUser = new NpgsqlCommand(
                "INSERT INTO users (username, full_name, email, password_hash) " +
                "VALUES (@username, @full_name, @email, @password_hash)",
                connection,
                transaction))
            {
                insertUser.Parameters.AddWithValue("username", user.Username);
                insertUser.Parameters.AddWithValue("full_name", user.FullName);
                insertUser.Parameters.AddWithValue("email", user.Email);
                insertUser.Parameters.AddWithValue("password_hash", passwordHash);
                insertUser.ExecuteNonQuery();
            }

            using (var insertRole = new NpgsqlCommand(
                "INSERT INTO user_roles (user_id, role_id) " +
                "SELECT u.id, r.id FROM users u CROSS JOIN roles r " +
                "WHERE u.username = @username AND r.code = @role_code",
                connection,
                transaction))
            {
                insertRole.Parameters.AddWithValue("username", user.Username);
                insertRole.Parameters.AddWithValue("role_code", user.RoleCode);
                insertRole.ExecuteNonQuery();
            }

            using (var audit = new NpgsqlCommand(
                "INSERT INTO audit_log (actor_username, action, entity_type, entity_id, reason) " +
                "SELECT 'system', 'USER_CREATED', 'user', id::text, 'demo user seeding' " +
                "FROM users WHERE username = @username",
                connection,
                transaction))
            {
                audit.Parameters.AddWithValue("username", user.Username);
                audit.ExecuteNonQuery();
            }

            transaction.Commit();
            created.Add(user.Username);
        }

        return created;
    }
}

public sealed record DemoUser(string Username, string FullName, string Email, string RoleCode);
