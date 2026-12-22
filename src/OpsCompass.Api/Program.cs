using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpsCompass.Api.Database;

var builder = WebApplication.CreateBuilder(args);

// Health checks: "/health" is liveness (the process is up), "/health/ready" also checks the database.
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

var app = builder.Build();

// Migrations run at startup only when explicitly enabled (see appsettings.Development.json).
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    var connectionString = app.Configuration.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "Database:MigrateOnStartup is enabled but the connection string 'Default' is not configured.");
    }

    DatabaseMigrator.Migrate(connectionString);
}

app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
});

app.Run();

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
