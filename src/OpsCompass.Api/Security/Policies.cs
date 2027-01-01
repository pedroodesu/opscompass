using Microsoft.AspNetCore.Authorization;

namespace OpsCompass.Api.Security;

/// <summary>
/// Which roles may call each protected action. Rules that depend on the record (for example "only your
/// own incident") stay in the services, and the critical ones are enforced again by the database.
/// </summary>
public static class Policies
{
    /// <summary>Open incidents and changes. Auditors are read-only.</summary>
    public const string RecordWriter = "RecordWriter";

    public const string IncidentAssigner = "IncidentAssigner";

    public const string ChangeScheduler = "ChangeScheduler";

    public const string ChangeApprover = "ChangeApprover";

    public const string IndicatorReader = "IndicatorReader";

    public const string AuditReader = "AuditReader";

    public static void AddOpsCompassPolicies(this AuthorizationOptions options)
    {
        options.AddPolicy(RecordWriter, p => p.RequireRole("REQUESTER", "ANALYST", "APPROVER", "ADMINISTRATOR"));
        options.AddPolicy(IncidentAssigner, p => p.RequireRole("ANALYST", "ADMINISTRATOR"));
        options.AddPolicy(ChangeScheduler, p => p.RequireRole("ANALYST", "ADMINISTRATOR"));
        options.AddPolicy(ChangeApprover, p => p.RequireRole("APPROVER"));
        options.AddPolicy(IndicatorReader, p => p.RequireRole("ANALYST", "APPROVER", "ADMINISTRATOR", "AUDITOR"));
        options.AddPolicy(AuditReader, p => p.RequireRole("AUDITOR", "ADMINISTRATOR"));
    }
}
