using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpsCompass.Api.Audit;
using OpsCompass.Api.Auth;
using OpsCompass.Api.Changes;
using OpsCompass.Api.Database;
using OpsCompass.Api.Incidents;
using OpsCompass.Api.Indicators;
using OpsCompass.Api.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
builder.Services.AddSingleton(TimeProvider.System);

// JWT settings are validated when the app starts: a missing or short signing key stops the API with a clear message.
builder.Services.AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.SectionName))
    .Validate(
        options => options.SigningKey.Length >= JwtOptions.MinimumSigningKeyLength,
        $"Jwt:SigningKey must be set and have at least {JwtOptions.MinimumSigningKeyLength} characters. " +
        "Run scripts/setup-local-db.ps1 or set the environment variable Jwt__SigningKey.")
    .Validate(
        options => options.ExpiresMinutes is >= 1 and <= 1440,
        "Jwt:ExpiresMinutes must be between 1 and 1440.")
    .ValidateOnStart();
builder.Services.AddSingleton<ITokenService, JwtTokenService>();
builder.Services.AddSingleton<UserAuthenticator>();
builder.Services.AddSingleton<AuditService>();
builder.Services.AddSingleton<IncidentService>();
builder.Services.AddSingleton<ChangeService>();
builder.Services.AddSingleton<IndicatorService>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;
        bearer.MapInboundClaims = false; // keep the short claim names ("sub", "role", ...)
        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(jwt.SigningKey)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256], // refuses "alg: none" and other algorithms
            NameClaimType = "preferred_username",
            RoleClaimType = "role",
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AuditEndpoints.ReaderPolicy, policy => policy.RequireRole("AUDITOR", "ADMINISTRATOR"));
});

// Health checks: "/health" is liveness (the process is up), "/health/ready" also checks the database.
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

var app = builder.Build();

// Fail fast on a bad JWT configuration, before the host starts. When the host itself failed to start,
// the test server sometimes reported ObjectDisposedException instead of the configuration error.
_ = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

var migrateOnStartup = app.Configuration.GetValue<bool>("Database:MigrateOnStartup");
var seedDemoUsers = app.Configuration.GetValue<bool>("Database:SeedDemoUsers");

// Demo accounts have a public password, so they can never be created in Production.
if (seedDemoUsers && app.Environment.IsProduction())
{
    throw new InvalidOperationException("Database:SeedDemoUsers must not be enabled in Production.");
}

if (migrateOnStartup || seedDemoUsers)
{
    var connectionString = app.Configuration.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "Database:MigrateOnStartup or Database:SeedDemoUsers is enabled but the connection string 'Default' is not configured.");
    }

    if (migrateOnStartup)
    {
        DatabaseMigrator.Migrate(connectionString);
    }

    if (seedDemoUsers)
    {
        var created = DemoUserSeeder.Seed(connectionString, app.Services.GetRequiredService<IPasswordHasher>());
        app.Logger.LogInformation("Demo users created: {Count} ({Usernames})", created.Count, string.Join(", ", created));
    }
}

app.UseAuthentication();
app.UseAuthorization();

app.MapAuthEndpoints();
app.MapAuditEndpoints();
app.MapIncidentEndpoints();
app.MapChangeEndpoints();
app.MapIndicatorEndpoints();

app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
});

app.Run();

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
