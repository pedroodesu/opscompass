using System.Security.Claims;
using OpsCompass.Api.Audit;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Auth;

public sealed record LoginRequest(string? Username, string? Password);

public sealed record LoginResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAtUtc);

public sealed record MeResponse(string Id, string Username, string FullName, IReadOnlyList<string> Roles);

public static class AuthEndpoints
{
    private const int MaxUsernameLength = 200;
    private const int MaxPasswordLength = 1024;

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth");
        group.MapPost("/login", LoginAsync);
        group.MapGet("/me", Me).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        UserAuthenticator authenticator,
        ITokenService tokenService,
        AuditService auditService,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Username and password are required.");
        }

        // Reject impossible input early: control characters cannot be stored, and huge values only waste work.
        if (request.Username.Length > MaxUsernameLength
            || request.Username.Any(char.IsControl)
            || request.Password.Length > MaxPasswordLength)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Username or password has an invalid format.");
        }

        var result = await authenticator.AuthenticateAsync(request.Username, request.Password, cancellationToken);
        if (result.User is null)
        {
            // The audit trail keeps the real reason. The answer to the caller is always the same, so it
            // never reveals which usernames exist.
            await auditService.RecordAsync(
                new AuditEvent(
                    UserAuthenticator.NormalizeUsername(request.Username),
                    ActorId: null,
                    Action: "LOGIN_FAILED",
                    Reason: result.FailureReason),
                cancellationToken);
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid username or password.");
        }

        var user = result.User;
        await auditService.RecordAsync(
            new AuditEvent(user.Username, user.Id, "LOGIN_SUCCEEDED", "user", user.Id.ToString()),
            cancellationToken);

        var token = tokenService.CreateToken(user);
        return Results.Ok(new LoginResponse(token.Value, "Bearer", token.ExpiresAtUtc));
    }

    private static IResult Me(ClaimsPrincipal principal)
    {
        var roles = principal.FindAll("role").Select(claim => claim.Value).ToList();
        return Results.Ok(new MeResponse(
            principal.FindFirst("sub")?.Value ?? string.Empty,
            principal.FindFirst("preferred_username")?.Value ?? string.Empty,
            principal.FindFirst("name")?.Value ?? string.Empty,
            roles));
    }
}
