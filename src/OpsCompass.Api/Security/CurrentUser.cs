using System.Security.Claims;

namespace OpsCompass.Api.Security;

/// <summary>The caller, read from the claims of the validated JWT.</summary>
public sealed record CurrentUser(Guid Id, string Username, IReadOnlySet<string> Roles)
{
    public static CurrentUser From(ClaimsPrincipal principal)
    {
        if (!Guid.TryParse(principal.FindFirst("sub")?.Value, out var id))
        {
            throw new InvalidOperationException("The token has no valid 'sub' claim.");
        }

        return new CurrentUser(
            id,
            principal.FindFirst("preferred_username")?.Value ?? string.Empty,
            principal.FindAll("role").Select(claim => claim.Value).ToHashSet());
    }

    public bool IsInAnyRole(params string[] roles) => roles.Any(role => Roles.Contains(role));
}
