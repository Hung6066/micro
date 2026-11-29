using His.Hope.IdentityService.Application.DevicePosture;
using His.Hope.IdentityService.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace His.Hope.IdentityService.Application.OpenShip;

/// <summary>Console and infrastructure access derived from IAM state for one user.</summary>
/// <param name="Groups">
/// Active IAM group keys with a configured prefix, plus the dynamic break-glass
/// groups of every approved, unexpired elevation grant.
/// </param>
/// <param name="WriteUntil">End of the latest active, approved console-write break-glass window, if any.</param>
/// <param name="ElevatedUntil">
/// Earliest expiry among the grants behind the dynamic break-glass groups, if
/// any. A token carrying those groups must not live past this instant.
/// </param>
/// <param name="DeniedReason">
/// Set when the Zero Trust device posture gate (Enforce mode) removed every console group, for
/// example no_enrolled_device or no_passing_fresh_device.
/// </param>
public sealed record OpenShipConsoleAccess(
    IReadOnlyList<string> Groups,
    DateTime? WriteUntil,
    DateTime? ElevatedUntil = null,
    string? DeniedReason = null);

public interface IOpenShipConsoleAccessResolver
{
    Task<OpenShipConsoleAccess> ResolveAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>
/// Resolves OpenShip console roles (IAM groups), time-boxed console write and
/// infrastructure elevation (approved break-glass) for a user. Everything is
/// evaluated server-side on every call so revoking a membership or a
/// break-glass request takes effect on the next token issuance or lookup.
/// </summary>
public sealed class OpenShipConsoleAccessResolver : IOpenShipConsoleAccessResolver
{
    private readonly IApplicationDbContext _db;
    private readonly OpenShipConsoleOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly IOperatorDevicePostureGate? _devicePosture;

    public OpenShipConsoleAccessResolver(
        IApplicationDbContext db,
        IOptions<OpenShipConsoleOptions> options,
        TimeProvider timeProvider,
        IOperatorDevicePostureGate? devicePosture = null)
    {
        _db = db;
        _options = options.Value;
        _timeProvider = timeProvider;
        _devicePosture = devicePosture;
    }

    public async Task<OpenShipConsoleAccess> ResolveAsync(Guid userId, CancellationToken cancellationToken)
    {
        var groupKeys = await _db.IamGroupMemberships.AsNoTracking()
            .TagWith("Identity.OpenShip.ResolveConsoleGroups")
            .Where(membership => membership.UserId == userId)
            .Join(_db.IamGroups.AsNoTracking().Where(group => group.IsActive),
                membership => membership.GroupId,
                group => group.Id,
                (_, group) => group.Key)
            .ToListAsync(cancellationToken);

        // Prefix filtering is done in memory with an ordinal comparison so the
        // result does not depend on database collation or LIKE escaping.
        var groups = groupKeys
            .Where(_options.IsIssuedGroup)
            .ToHashSet(StringComparer.Ordinal);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var writePermission = _options.WritePermission;
        var elevationPermissions = _options.BreakGlassGroups.Select(item => item.Permission).ToArray();
        var grants = await _db.BreakGlassRequests.AsNoTracking()
            .TagWith("Identity.OpenShip.ResolveBreakGlass")
            .Where(item => item.SubjectUserId == userId &&
                (item.PermissionCode == writePermission || elevationPermissions.Contains(item.PermissionCode)) &&
                item.Status == "approved" &&
                item.RevokedAt == null &&
                item.ExpiresAt > now)
            .Select(item => new { item.PermissionCode, item.ExpiresAt })
            .ToListAsync(cancellationToken);

        DateTime? writeUntil = grants
            .Where(grant => grant.PermissionCode == writePermission)
            .Select(grant => (DateTime?)grant.ExpiresAt)
            .Max();

        DateTime? elevatedUntil = null;
        foreach (var mapping in _options.BreakGlassGroups)
        {
            // The token must end with the first grant that lapses, but a group
            // stays as long as any of its own grants is still active.
            var latest = grants
                .Where(grant => string.Equals(grant.PermissionCode, mapping.Permission, StringComparison.Ordinal))
                .Select(grant => (DateTime?)grant.ExpiresAt)
                .Max();
            if (latest is null)
                continue;
            groups.Add(mapping.Group);
            elevatedUntil = elevatedUntil is null || latest < elevatedUntil ? latest : elevatedUntil;
        }

        // Zero Trust 2.3: in Enforce mode a privileged user without an enabled device that has a
        // fresh passing posture report gets no console groups (an approved zerotrust.device.exempt
        // break-glass exempts them). Warn and Off only log inside the gate.
        if (groups.Count > 0 && _devicePosture is not null)
        {
            var posture = await _devicePosture.EvaluateConsoleAccessAsync(userId, cancellationToken);
            if (!posture.Allowed)
                return new OpenShipConsoleAccess([], null, null, posture.Reason);
        }

        return new OpenShipConsoleAccess(
            groups.Order(StringComparer.Ordinal).ToArray(),
            writeUntil,
            elevatedUntil);
    }
}
