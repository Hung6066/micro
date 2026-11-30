using His.Hope.IdentityService.Domain.Entities;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Risk events IdentityService itself raises for database access (design section 9). Per contract 16.1
/// risk and session events go to Loki only (structured log, <c>log_type=db_access</c>, <c>record=risk</c>),
/// never to the audit table.
/// </summary>
public static class DbAccessRiskEvents
{
    public const string LoggerName = "DbAccess.Risk";

    public static void Write(ILoggerFactory loggers, string riskEvent, DbAccessGrant grant, string? actorEmail, string? detail = null)
    {
        var logger = loggers.CreateLogger(LoggerName);
        using (logger.BeginScope(new Dictionary<string, object?>
               {
                   ["log_type"] = "db_access",
                   ["record"] = "risk",
                   ["risk_event"] = riskEvent,
                   ["grant_id"] = grant.Id.ToString("D"),
                   ["user_id"] = grant.RequestedBy.ToString("D"),
                   ["db"] = grant.DbName,
                   ["level"] = grant.Level,
               }))
        {
            logger.LogWarning(
                "db_access_risk {RiskEvent} grant {GrantId} db {Db} ({DataClass}) level {Level} user {Requester} actor {Actor} {Detail}",
                riskEvent, grant.Id, grant.DbName, grant.DataClass, grant.Level, grant.RequestedByEmail, actorEmail, detail);
        }
    }
}
