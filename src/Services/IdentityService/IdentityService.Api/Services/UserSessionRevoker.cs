using System.Diagnostics;
using System.Text.Json;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Domain.Entities;

namespace His.Hope.IdentityService.Api.Services;

/// <summary>
/// <see cref="IUserSessionRevoker"/> for leaver paths outside the API layer: the
/// same revocation the HR webhook and SCIM use (<see cref="UserSessionRevocation"/>),
/// followed by an audit entry, since there is no request to attribute it to.
/// </summary>
internal sealed class UserSessionRevoker(IServiceProvider services, IApplicationDbContext db) : IUserSessionRevoker
{
    public async Task RevokeAllAsync(Guid userId, string source, string reason, CancellationToken ct)
    {
        await UserSessionRevocation.RevokeAllAsync(services, userId, ct, reason: "leaver");
        db.AuditLogs.Add(new AuditLog
        {
            UserId = "system",
            UserName = source,
            Action = "USER_SESSIONS_REVOKE",
            ResourceType = "User",
            ResourceId = userId.ToString("D"),
            Details = JsonSerializer.Serialize(new { reason, source }),
            CorrelationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"),
            Outcome = "success",
            Source = source
        });
        await db.SaveChangesAsync(ct);
    }
}
