using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpsCompass.Api.Database;
using OpsCompass.Api.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();

// Health checks: "/health" is liveness (the process is up), "/health/ready" also checks the database.
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

var app = builder.Build();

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

app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
});

app.Run();

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
