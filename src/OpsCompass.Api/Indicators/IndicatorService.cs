using Dapper;
using Npgsql;

namespace OpsCompass.Api.Indicators;

public sealed class IndicatorsResponse
{
    public DateTime FromUtc { get; set; }

    public DateTime ToUtc { get; set; }

    public long IncidentsOpened { get; set; }

    public long IncidentsResolved { get; set; }

    public long ResolvedWithinSla { get; set; }

    public decimal? SlaCompliancePct { get; set; }

    public long OpenBreached { get; set; }

    public long ChangesOpened { get; set; }

    public long ChangesCompleted { get; set; }

    public long ChangesFailed { get; set; }

    public long ChangesRejected { get; set; }

    public decimal? ChangeSuccessPct { get; set; }
}

/// <summary>Reads the indicators calculated by the database (migration 0009).</summary>
public sealed class IndicatorService(IConfiguration configuration)
{
    private const string Sql =
        "SELECT incidents_opened AS IncidentsOpened, incidents_resolved AS IncidentsResolved, " +
        "resolved_within_sla AS ResolvedWithinSla, sla_compliance_pct AS SlaCompliancePct, " +
        "open_breached AS OpenBreached, changes_opened AS ChangesOpened, changes_completed AS ChangesCompleted, " +
        "changes_failed AS ChangesFailed, changes_rejected AS ChangesRejected, " +
        "change_success_pct AS ChangeSuccessPct FROM operational_indicators(@From, @To)";

    public async Task<IndicatorsResponse> GetAsync(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Connection string 'Default' is not configured.");
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var result = await connection.QuerySingleAsync<IndicatorsResponse>(new CommandDefinition(
            Sql, new { From = fromUtc, To = toUtc }, cancellationToken: cancellationToken));
        result.FromUtc = fromUtc;
        result.ToUtc = toUtc;
        return result;
    }
}
