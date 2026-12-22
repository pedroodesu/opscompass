using System.Security.Claims;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Auth;

public sealed record LoginRequest(string? Username, string? Password);

public sealed record LoginResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAtUtc);

public sealed record MeResponse(string Id, string Username, string FullName, IReadOnlyList<string> Roles);

public static class AuthEndpoints
{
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
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Username and password are required.");
        }

        var user = await authenticator.AuthenticateAsync(request.Username, request.Password, cancellationToken);
        if (user is null)
        {
            // Same answer for wrong password, unknown user and inactive user: do not reveal which one it was.
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid username or password.");
        }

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
