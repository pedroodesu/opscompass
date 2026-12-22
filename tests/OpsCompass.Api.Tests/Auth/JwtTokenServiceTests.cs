using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpsCompass.Api.Security;

namespace OpsCompass.Api.Tests.Auth;

public class JwtTokenServiceTests
{
    private static TokenValidationParameters ParametersFor(string signingKey) => new()
    {
        ValidIssuer = "opscompass",
        ValidAudience = "opscompass-clients",
        IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(signingKey)),
        ClockSkew = TimeSpan.Zero,
    };

    [Fact]
    public async Task CreateToken_ProducesATokenThatValidatesAndCarriesTheClaims()
    {
        var user = new AuthenticatedUser(Guid.NewGuid(), "admin.demo", "Demo Administrator", ["ADMINISTRATOR", "AUDITOR"]);
        var token = TokenFactory.Create(user);

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, ParametersFor(TestJwt.SigningKey));

        Assert.True(result.IsValid);
        Assert.Equal(user.Id.ToString(), result.ClaimsIdentity.FindFirst("sub")?.Value);
        Assert.Equal("admin.demo", result.ClaimsIdentity.FindFirst("preferred_username")?.Value);
        Assert.Equal(
            new[] { "ADMINISTRATOR", "AUDITOR" },
            result.ClaimsIdentity.FindAll("role").Select(claim => claim.Value).OrderBy(value => value).ToArray());
    }

    [Fact]
    public async Task Token_SignedWithAnotherKey_IsRejected()
    {
        var token = TokenFactory.Create(TokenFactory.Analyst, signingKey: "another-signing-key-0123456789-abcdefghijklmnop");

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, ParametersFor(TestJwt.SigningKey));

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task Token_IsRejectedAfterItExpires()
    {
        var twoHoursAgo = new FixedTimeProvider(DateTimeOffset.UtcNow.AddHours(-2)); // default lifetime is 60 minutes
        var token = TokenFactory.Create(TokenFactory.Analyst, timeProvider: twoHoursAgo);

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, ParametersFor(TestJwt.SigningKey));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void CreateToken_ReportsWhenTheTokenExpires()
    {
        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        var options = Microsoft.Extensions.Options.Options.Create(new JwtOptions { SigningKey = TestJwt.SigningKey, ExpiresMinutes = 15 });

        var token = new JwtTokenService(options, new FixedTimeProvider(now)).CreateToken(TokenFactory.Analyst);

        Assert.Equal(now.AddMinutes(15), token.ExpiresAtUtc);
    }
}
