using System.Text.Json;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.DbAccess;

/// <summary>
/// Zero Trust 3.4 for database access: closes pending and active grants without a person in the
/// loop (risk score, critical alert). db-access-gateway sees "revoked" within 60 s or before the next
/// write, closes the session and revokes the Vault lease.
/// </summary>
public static class DbAccessAutomatedRevocation
{
    public const string ResourceType = "DbAccessGrant";

    public sealed record RevokedGrant(Guid Id, Guid UserId, string Email, string Db, string Level, string PreviousStatus);

    public static async Task<IReadOnlyList<RevokedGrant>> RevokeAsync(
        IdentityDbContext db, Guid? userId, string? dbName, string reason, string actor, string correlationId,
        DateTime now, CancellationToken ct)
    {
        var query = db.DbAccessGrants.Where(item =>
            item.Status == DbAccessGrant.StatusActive || item.Status == DbAccessGrant.StatusPending);
        if (userId is { } user)
            query = query.Where(item => item.RequestedBy == user);
        if (!string.IsNullOrWhiteSpace(dbName))
            query = query.Where(item => item.DbName == dbName);
        var targets = await query.ToListAsync(ct);
        var revoked = new List<RevokedGrant>();
        var fitted = reason.Length > 500 ? reason[..500] : reason;
        foreach (var grant in targets)
        {
            var previous = grant.Status;
            // Atomic per grant: a person revoking at the same moment wins without a double audit.
            var closed = await db.DbAccessGrants
                .Where(item => item.Id == grant.Id && item.Status == previous)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, DbAccessGrant.StatusRevoked)
                    .SetProperty(item => item.ClosedAt, now)
                    .SetProperty(item => item.ClosedByEmail, actor)
                    .SetProperty(item => item.CloseReason, fitted), ct);
            if (closed != 1)
                continue;
            revoked.Add(new RevokedGrant(grant.Id, grant.RequestedBy, grant.RequestedByEmail, grant.DbName, grant.Level, previous));
            db.AuditLogs.Add(new AuditLog
            {
                UserId = "system",
                UserName = actor,
                Action = "AUTHZ_DB_ACCESS_GRANT_AUTO_REVOKE",
                ResourceType = ResourceType,
                ResourceId = grant.Id.ToString("D"),
                Details = JsonSerializer.Serialize(new { reason = fitted, audience = "identity-control-plane", principalType = "workload" }),
                BeforeJson = JsonSerializer.Serialize(new { grant.Id, grant.DbName, grant.Level, Status = previous, grant.RequestedByEmail }),
                AfterJson = JsonSerializer.Serialize(new { grant.Id, Status = DbAccessGrant.StatusRevoked, CloseReason = fitted }),
                CorrelationId = correlationId,
                Outcome = "success",
                Source = "authorization-control-plane",
            });
        }
        if (revoked.Count > 0)
            await db.SaveChangesAsync(ct);
        return revoked;
    }
}
