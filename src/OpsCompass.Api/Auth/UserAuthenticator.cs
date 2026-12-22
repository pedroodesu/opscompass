using Dapper;
using Npgsql;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Auth;

/// <summary>
/// The outcome of a login attempt. On failure, FailureReason is one of "unknown_user", "wrong_password" or
/// "inactive_user". It goes to the audit trail only; the API answers all failures the same way.
/// </summary>
public sealed record AuthenticationResult(AuthenticatedUser? User, string? FailureReason)
{
    public static AuthenticationResult Success(AuthenticatedUser user) => new(user, null);

    public static AuthenticationResult Failure(string reason) => new(null, reason);
}

/// <summary>Checks a username and password against the users table.</summary>
public sealed class UserAuthenticator
{
    private const string UserSql =
        "SELECT id AS Id, username AS Username, full_name AS FullName, " +
        "password_hash AS PasswordHash, is_active AS IsActive " +
        "FROM users WHERE username = @username";

    private const string RolesSql =
        "SELECT r.code FROM user_roles ur JOIN roles r ON r.id = ur.role_id " +
        "WHERE ur.user_id = @id ORDER BY r.id";

    private readonly IConfiguration _configuration;
    private readonly IPasswordHasher _passwordHasher;
    private readonly Lazy<string> _dummyHash;

    public UserAuthenticator(IConfiguration configuration, IPasswordHasher passwordHasher)
    {
        _configuration = configuration;
        _passwordHasher = passwordHasher;
        _dummyHash = new Lazy<string>(() => passwordHasher.Hash(Guid.NewGuid().ToString("N")));
    }

    /// <summary>Normalizes a typed username the same way the database stores it.</summary>
    public static string NormalizeUsername(string username) => username.Trim().ToLowerInvariant();

    public async Task<AuthenticationResult> AuthenticateAsync(
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        var connectionString = _configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Connection string 'Default' is not configured.");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var row = await connection.QuerySingleOrDefaultAsync<UserRow>(
            new CommandDefinition(
                UserSql,
                new { username = NormalizeUsername(username) },
                cancellationToken: cancellationToken));

        // Always verify one hash, even for unknown users, so the response time does not reveal
        // whether a username exists.
        var passwordMatches = _passwordHasher.Verify(row?.PasswordHash ?? _dummyHash.Value, password);

        if (row is null)
        {
            return AuthenticationResult.Failure("unknown_user");
        }

        if (!passwordMatches)
        {
            return AuthenticationResult.Failure("wrong_password");
        }

        if (!row.IsActive)
        {
            return AuthenticationResult.Failure("inactive_user");
        }

        var roles = (await connection.QueryAsync<string>(
            new CommandDefinition(RolesSql, new { id = row.Id }, cancellationToken: cancellationToken))).ToList();

        return AuthenticationResult.Success(new AuthenticatedUser(row.Id, row.Username, row.FullName, roles));
    }

    internal sealed class UserRow
    {
        public Guid Id { get; set; }

        public string Username { get; set; } = string.Empty;

        public string FullName { get; set; } = string.Empty;

        public string PasswordHash { get; set; } = string.Empty;

        public bool IsActive { get; set; }
    }
}
