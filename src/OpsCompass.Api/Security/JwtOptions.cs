namespace OpsCompass.Api.Security;

/// <summary>
/// JWT settings (section "Jwt"). The signing key is a secret: it comes from user-secrets locally and from
/// the environment variable Jwt__SigningKey in CI and containers. It is never committed.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public const int MinimumSigningKeyLength = 32;

    public string Issuer { get; set; } = "opscompass";

    public string Audience { get; set; } = "opscompass-clients";

    public string SigningKey { get; set; } = string.Empty;

    public int ExpiresMinutes { get; set; } = 60;
}
