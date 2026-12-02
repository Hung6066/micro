using System.Text.Json;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.Infrastructure.Audit;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Services;

/// <summary>
/// Lifecycle of the roles an approved access request granted. Approval adds only the requested
/// roles the subject did not already hold and records them on the request
/// (<see cref="AccessRequest.GrantedRoleIdsJson"/>); when the access window ends, or an admin
/// revokes the request early, exactly those roles are removed again. A role is kept when another
/// still-active approved request of the same subject also asked for it; that request then takes
/// over the role, so it is removed when that request ends. Legacy approvals (no recorded grant,
/// no access expiry) are never touched.
/// </summary>
public sealed class AccessRequestGrantService
{
    public const int MinAccessHours = 1;
    public const int MaxAccessHours = 72;
    public const string ExpiryActor = "system:access-request-expiry";
    public const int SweepBatchSize = 100;

    private readonly IdentityDbContext _db;
    private readonly UserManager<User> _userManager;
    private readonly RoleManager<Role> _roleManager;
    private readonly IAuditService _audit;
    private readonly IServiceProvider _services;
    private readonly ILogger<AccessRequestGrantService> _logger;

    public AccessRequestGrantService(
        IdentityDbContext db,
        UserManager<User> userManager,
        RoleManager<Role> roleManager,
        IAuditService audit,
        IServiceProvider services,
        ILogger<AccessRequestGrantService> logger)
    {
        _db = db;
        _userManager = userManager;
        _roleManager = roleManager;
        _audit = audit;
        _services = services;
        _logger = logger;
    }

    public static int ClampAccessHours(int hours) => Math.Clamp(hours, MinAccessHours, MaxAccessHours);

    public static DateTime ComputeAccessExpiry(DateTime approvedAt, int durationHours) =>
        approvedAt.AddHours(ClampAccessHours(durationHours));

    /// <summary>Approved, time-bound, not yet revoked (the window may already have passed but not been swept).</summary>
    public static bool IsRevocable(AccessRequest item) =>
        item.Status == "approved" && item.AccessRevokedAt is null &&
        item.AccessExpiresAt is not null && item.GrantedRoleIdsJson is not null;

    /// <summary>
    /// Removes the roles of every approved request whose access window has ended and that was
    /// not revoked yet, rotates the subject's security stamp, ends their sessions and writes an
    /// audit entry per request. Returns how many requests were closed. One failing request does
    /// not stop the batch; it is retried on the next sweep.
    /// </summary>
    public async Task<int> RevokeExpiredAsync(DateTime now, CancellationToken ct)
    {
        var dueIds = await _db.AccessRequests
            .Where(item => item.Status == "approved" && item.AccessRevokedAt == null &&
                           item.AccessExpiresAt != null && item.AccessExpiresAt <= now &&
                           item.GrantedRoleIdsJson != null)
            .OrderBy(item => item.AccessExpiresAt)
            .Select(item => item.Id)
            .Take(SweepBatchSize)
            .ToListAsync(ct);

        var revoked = 0;
        foreach (var id in dueIds)
        {
            try
            {
                var item = await _db.AccessRequests.FirstAsync(request => request.Id == id, ct);
                if (!IsRevocable(item))
                    continue;

                var outcome = await RevokeAsync(item, now, ct, source: "expiry");
                _db.AuditLogs.Add(new AuditLog
                {
                    UserId = ExpiryActor,
                    Action = "AUTHZ_ACCESS_EXPIRE",
                    ResourceType = nameof(AccessRequest),
                    ResourceId = item.Id.ToString(),
                    Details = JsonSerializer.Serialize(new
                    {
                        reason = "Time-bound access expired; the roles this request granted were removed.",
                        audience = "identity-control-plane",
                        principalType = "system"
                    }),
                    BeforeJson = item.GrantedRoleIdsJson,
                    AfterJson = Snapshot(item, outcome),
                    Outcome = "success",
                    Source = "authorization-control-plane",
                    CorrelationId = $"access-request-expiry:{item.Id:N}"
                });
                await _db.SaveChangesAsync(ct);
                await _audit.LogPhiAccessAsync(new PhiAuditEntry
                {
                    UserId = item.SubjectUserId.ToString(),
                    ResourceType = nameof(AccessRequest),
                    ResourceId = item.Id.ToString("D"),
                    Action = "EXPIRE",
                    HttpMethod = "WORKER",
                    Path = "access-requests/expiry"
                }, ct);
                revoked++;
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordAccessGrantExpired();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _db.ChangeTracker.Clear();
                _logger.LogError(ex, "Failed to revoke expired access request {AccessRequestId}; it will be retried", id);
            }
        }

        return revoked;
    }

    /// <summary>
    /// Ends one approved access request: removes the roles it granted that no other still-active
    /// approved request of the same subject also asked for, sets <see cref="AccessRequest.AccessRevokedAt"/>
    /// and, when a role was removed, rotates the security stamp and ends the subject's sessions.
    /// The caller writes the audit entry.
    /// </summary>
    public async Task<AccessRevocationOutcome> RevokeAsync(AccessRequest item, DateTime now, CancellationToken ct, string source = "early")
    {
        if (!IsRevocable(item))
            throw new InvalidOperationException($"Access request {item.Id} is not an active time-bound grant.");

        var granted = ParseRoleIds(item.GrantedRoleIdsJson);
        var removed = new List<string>();
        var retained = new List<string>();
        var user = await _userManager.FindByIdAsync(item.SubjectUserId.ToString());
        item.AccessRevokedAt = now;

        if (granted.Count > 0 && user is not null)
        {
            var others = await _db.AccessRequests
                .Where(other => other.SubjectUserId == item.SubjectUserId && other.Id != item.Id &&
                                other.Status == "approved" && other.AccessRevokedAt == null &&
                                other.AccessExpiresAt != null && other.AccessExpiresAt > now &&
                                other.GrantedRoleIdsJson != null)
                .ToListAsync(ct);
            var currentRoles = await _userManager.GetRolesAsync(user);

            foreach (var roleId in granted)
            {
                var role = await _roleManager.FindByIdAsync(roleId.ToString());
                if (role?.Name is null)
                    continue;
                // Already removed elsewhere (an access review, an admin): nothing left to take back.
                if (!currentRoles.Contains(role.Name, StringComparer.OrdinalIgnoreCase))
                    continue;

                var heir = others
                    .Where(other => ParseRoleIds(other.RoleIdsJson).Contains(roleId) ||
                                    ParseRoleIds(other.GrantedRoleIdsJson).Contains(roleId))
                    .OrderByDescending(other => other.AccessExpiresAt)
                    .FirstOrDefault();
                if (heir is not null)
                {
                    var heirGranted = ParseRoleIds(heir.GrantedRoleIdsJson);
                    if (heirGranted.Add(roleId))
                        heir.GrantedRoleIdsJson = SerializeRoleIds(heirGranted);
                    retained.Add(role.Name);
                    continue;
                }

                removed.Add(role.Name);
            }

            if (removed.Count > 0)
            {
                var result = await _userManager.RemoveFromRolesAsync(user, removed);
                if (!result.Succeeded)
                    throw new InvalidOperationException(
                        $"Unable to remove roles granted by access request {item.Id}: " +
                        string.Join(", ", result.Errors.Select(error => error.Code)));
            }
        }

        await _db.SaveChangesAsync(ct);

        if (removed.Count > 0 && user is not null)
        {
            await _userManager.UpdateSecurityStampAsync(user);
            await UserSessionRevocation.RevokeAllAsync(_services, user.Id, ct, reason: "access_grant_ended");
        }

        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordAccessGrantRevoked(source);
        return new AccessRevocationOutcome(removed, retained);
    }

    /// <summary>
    /// Approved before time-bound access existed (micro d11d90ea): approval replaced the subject's
    /// roles permanently, so there is no recorded grant and no access expiry. Not yet cleaned up.
    /// </summary>
    public static bool IsLegacyApproval(AccessRequest item) =>
        item.Status == "approved" && item.AccessRevokedAt is null &&
        item.AccessExpiresAt is null && item.GrantedRoleIdsJson is null;

    /// <summary>
    /// Clean-up of a legacy approval: removes the requested roles the subject still holds, except
    /// a role that another still-active time-bound request of the same subject also asked for
    /// (that request takes the role over, as in <see cref="RevokeAsync"/>). Sets
    /// <see cref="AccessRequest.AccessRevokedAt"/> and, when a role was removed, rotates the
    /// security stamp and ends the subject's sessions. The caller checks step-up and writes the audit.
    /// </summary>
    public async Task<AccessRevocationOutcome> RemoveLegacyRolesAsync(AccessRequest item, DateTime now, CancellationToken ct)
    {
        if (!IsLegacyApproval(item))
            throw new InvalidOperationException($"Access request {item.Id} is not an open legacy approval.");

        var requested = ParseRoleIds(item.RoleIdsJson);
        var removed = new List<string>();
        var retained = new List<string>();
        var user = await _userManager.FindByIdAsync(item.SubjectUserId.ToString());
        item.AccessRevokedAt = now;

        if (requested.Count > 0 && user is not null)
        {
            var others = await _db.AccessRequests
                .Where(other => other.SubjectUserId == item.SubjectUserId && other.Id != item.Id &&
                                other.Status == "approved" && other.AccessRevokedAt == null &&
                                other.AccessExpiresAt != null && other.AccessExpiresAt > now &&
                                other.GrantedRoleIdsJson != null)
                .ToListAsync(ct);
            var currentRoles = await _userManager.GetRolesAsync(user);

            foreach (var roleId in requested)
            {
                var role = await _roleManager.FindByIdAsync(roleId.ToString());
                if (role?.Name is null || !currentRoles.Contains(role.Name, StringComparer.OrdinalIgnoreCase))
                    continue;

                var heir = others
                    .Where(other => ParseRoleIds(other.RoleIdsJson).Contains(roleId))
                    .OrderByDescending(other => other.AccessExpiresAt)
                    .FirstOrDefault();
                if (heir is not null)
                {
                    var heirGranted = ParseRoleIds(heir.GrantedRoleIdsJson);
                    if (heirGranted.Add(roleId))
                        heir.GrantedRoleIdsJson = SerializeRoleIds(heirGranted);
                    retained.Add(role.Name);
                    continue;
                }

                removed.Add(role.Name);
            }

            if (removed.Count > 0)
            {
                var result = await _userManager.RemoveFromRolesAsync(user, removed);
                if (!result.Succeeded)
                    throw new InvalidOperationException(
                        $"Unable to remove roles of legacy access request {item.Id}: " +
                        string.Join(", ", result.Errors.Select(error => error.Code)));
            }
        }

        await _db.SaveChangesAsync(ct);

        if (removed.Count > 0 && user is not null)
        {
            await _userManager.UpdateSecurityStampAsync(user);
            await UserSessionRevocation.RevokeAllAsync(_services, user.Id, ct, reason: "access_grant_ended");
        }

        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordAccessGrantRevoked("legacy_cleanup");
        return new AccessRevocationOutcome(removed, retained);
    }

    public static string Snapshot(AccessRequest item, AccessRevocationOutcome outcome) => JsonSerializer.Serialize(new
    {
        item.Id,
        item.SubjectUserId,
        item.Status,
        item.GrantedRoleIdsJson,
        item.AccessExpiresAt,
        item.AccessRevokedAt,
        removedRoles = outcome.RemovedRoles,
        retainedRoles = outcome.RetainedRoles
    });

    public static HashSet<Guid> ParseRoleIds(string? json)
    {
        var ids = new HashSet<Guid>();
        if (string.IsNullOrWhiteSpace(json))
            return ids;
        foreach (var value in JsonSerializer.Deserialize<string[]>(json) ?? [])
        {
            if (Guid.TryParse(value, out var id))
                ids.Add(id);
        }
        return ids;
    }

    public static string SerializeRoleIds(IEnumerable<Guid> ids) =>
        JsonSerializer.Serialize(ids.Select(id => id.ToString("D")).ToArray());
}

public sealed record AccessRevocationOutcome(IReadOnlyList<string> RemovedRoles, IReadOnlyList<string> RetainedRoles);
