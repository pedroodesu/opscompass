using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace OpsCompass.Api.Security;

/// <summary>A user that proved their identity with a valid password.</summary>
public sealed record AuthenticatedUser(Guid Id, string Username, string FullName, IReadOnlyList<string> Roles);

public sealed record AccessToken(string Value, DateTimeOffset ExpiresAtUtc);

public interface ITokenService
{
    AccessToken CreateToken(AuthenticatedUser user);
}

/// <summary>
/// Issues signed JWTs (HMAC-SHA256). Claims use short names: "sub" (user id), "preferred_username",
/// "name" and one "role" claim per role (for example ANALYST).
/// </summary>
public sealed class JwtTokenService(IOptions<JwtOptions> options, TimeProvider timeProvider) : ITokenService
{
    public AccessToken CreateToken(AuthenticatedUser user)
    {
        var jwt = options.Value;
        var now = timeProvider.GetUtcNow();
        var expires = now.AddMinutes(jwt.ExpiresMinutes);

        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString()),
            new("preferred_username", user.Username),
            new("name", user.FullName),
        };
        claims.AddRange(user.Roles.Select(role => new Claim("role", role)));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                SecurityAlgorithms.HmacSha256),
        };

        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        return new AccessToken(token, expires);
    }
}
