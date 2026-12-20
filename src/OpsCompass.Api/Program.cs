var builder = WebApplication.CreateBuilder(args);

// Built-in health checks. A database check will be added here later.
builder.Services.AddHealthChecks();

var app = builder.Build();

app.MapHealthChecks("/health");

app.Run();

// Makes the Program class visible to the test project (WebApplicationFactory<Program>).
public partial class Program;
