using System.Reflection;
using DbUp;

namespace OpsCompass.Api.Database;

/// <summary>
/// Applies the versioned SQL migrations embedded in this assembly (Database/Migrations/*.sql).
/// DbUp records each applied script in the "schemaversions" table, so running it again on an
/// existing database only applies scripts that are new. Applied scripts must never be edited:
/// a change is always a new migration file.
/// </summary>
public static class DatabaseMigrator
{
    private const string MigrationsNamespace = ".Database.Migrations.";

    /// <summary>Applies pending migrations and returns the names of the scripts that were applied.</summary>
    /// <exception cref="InvalidOperationException">The database could not be reached or a script failed.</exception>
    public static IReadOnlyList<string> Migrate(string connectionString)
    {
        var upgrader = DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(
                Assembly.GetExecutingAssembly(),
                name => name.Contains(MigrationsNamespace, StringComparison.Ordinal)
                        && name.EndsWith(".sql", StringComparison.Ordinal))
            .WithTransactionPerScript()
            .LogToConsole()
            .Build();

        var result = upgrader.PerformUpgrade();

        if (!result.Successful)
        {
            throw new InvalidOperationException("Database migration failed: " + result.Error?.Message, result.Error);
        }

        return result.Scripts.Select(script => script.Name).ToList();
    }
}
