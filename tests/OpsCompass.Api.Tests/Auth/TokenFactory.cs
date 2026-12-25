using Microsoft.Extensions.Options;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Tests.Auth;

/// <summary>Builds tokens for tests, with a chosen signing key and clock.</summary>
public static class TokenFactory
{
    public static readonly AuthenticatedUser Analyst =
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "analyst.demo", "Demo Analyst", ["ANALYST"]);

    public static readonly AuthenticatedUser Requester =
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "requester.demo", "Demo Requester", ["REQUESTER"]);

    public static string Create(
        AuthenticatedUser user,
        string signingKey = TestJwt.SigningKey,
        TimeProvider? timeProvider = null)
    {
        var options = Options.Create(new JwtOptions { SigningKey = signingKey });
        return new JwtTokenService(options, timeProvider ?? TimeProvider.System).CreateToken(user).Value;
    }
}

/// <summary>A clock frozen at a given moment, to create already-expired tokens.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
