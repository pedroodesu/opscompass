namespace OpsCompass.Api.Tests.Database;

public class IntegrationSetupTests
{
    [Fact]
    public void Ci_ProvidesTheTestDatabase_SoIntegrationTestsAreNeverSilentlySkipped()
    {
        // GitHub Actions sets CI=true. Locally the variable is optional.
        if (Environment.GetEnvironmentVariable("CI") != "true")
        {
            return;
        }

        Assert.False(
            string.IsNullOrWhiteSpace(TestDatabase.AdminConnectionString),
            $"{TestDatabase.EnvironmentVariable} is not set in CI: PostgreSQL integration tests would be skipped.");
    }
}
