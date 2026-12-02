using System.Text.Json;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.SharedKernel.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace His.Hope.IdentityService.Application.Authorization;

/// <summary>Where a permission came from.</summary>
public static class EffectivePermissionSourceKinds
{
    public const string Role = "role";
    public const string PermissionSet = "permission-set";
    public const string BreakGlass = "break-glass";
}

/// <summary>Why a granted permission is not in the token.</summary>
public static class EffectivePermissionRemovalReasons
{
    /// <summary>An active permission boundary on the user does not allow it.</summary>
    public const string Boundary = "boundary";

    /// <summary>A boundary's allow-list could not be parsed, so every permission is denied.</summary>
    public const string MalformedBoundary = "malformed-boundary";

    /// <summary>Not a catalog permission nor in the namespace of an active registered service.</summary>
    public const string Catalog = "catalog";

    /// <summary>Configured super admins carry only control-plane permissions.</summary>
    public const string PrivilegedIdentityBoundary = "privileged-identity-boundary";
}

/// <summary>
/// One grant of a permission. <see cref="ViaGroupId"/> is set when a
/// permission set reaches the user through an IAM group.
/// </summary>
public sealed record EffectivePermissionSource(
    string Kind,
    string Id,
    string Name,
    string? ViaGroupId = null,
    string? ViaGroupName = null,
    DateTime? ExpiresAt = null);

public sealed record EffectivePermissionRemoval(string Reason, string? BoundaryId = null);

public sealed record EffectivePermissionGrant(string Code, IReadOnlyList<EffectivePermissionSource> Sources);

public sealed record RemovedEffectivePermission(
    string Code,
    IReadOnlyList<EffectivePermissionSource> Sources,
    EffectivePermissionRemoval RemovedBy);

/// <summary>
/// The permissions a human's token carries, with the reason each one is there
/// and the grants that were removed on the way.
/// </summary>
public sealed class EffectivePermissionResolution
{
    public EffectivePermissionResolution(
        IReadOnlyList<EffectivePermissionGrant> granted,
        IReadOnlyList<RemovedEffectivePermission> removed,
        IReadOnlyList<string> resourceConstraintsJson,
        IReadOnlyList<Guid> appliedBoundaryIds)
    {
        Granted = granted;
        Removed = removed;
        ResourceConstraintsJson = resourceConstraintsJson;
        AppliedBoundaryIds = appliedBoundaryIds;
    }

    /// <summary>Permission codes in the token, distinct (case-insensitive).</summary>
    public IReadOnlyList<string> Permissions => Granted.Select(grant => grant.Code).ToArray();

    public IReadOnlyList<EffectivePermissionGrant> Granted { get; }

    public IReadOnlyList<RemovedEffectivePermission> Removed { get; }

    /// <summary>Resource constraints of the boundaries that were applied (authorization_constraints claims).</summary>
    public IReadOnlyList<string> ResourceConstraintsJson { get; }

    public IReadOnlyList<Guid> AppliedBoundaryIds { get; }

    /// <summary>
    /// Restricts the result to control-plane permissions, as tokens of configured
    /// super admins are. The removed ones are reported, not dropped silently.
    /// </summary>
    public EffectivePermissionResolution WithPrivilegedIdentityBoundary()
    {
        var kept = Granted.Where(grant => PrivilegedIdentityPermissionBoundary.IsControlPlanePermission(grant.Code)).ToArray();
        if (kept.Length == Granted.Count) return this;
        var removed = Removed.Concat(Granted
                .Where(grant => !PrivilegedIdentityPermissionBoundary.IsControlPlanePermission(grant.Code))
                .Select(grant => new RemovedEffectivePermission(grant.Code, grant.Sources,
                    new EffectivePermissionRemoval(EffectivePermissionRemovalReasons.PrivilegedIdentityBoundary))))
            .ToArray();
        return new EffectivePermissionResolution(kept, removed, ResourceConstraintsJson, AppliedBoundaryIds);
    }
}

/// <summary>
/// The single definition of a human's effective permissions. The OIDC token
/// builder, the legacy JWT issuer, <c>/me/permissions</c> and the IAM analyzer
/// all resolve through here so an administrator sees exactly what a token
/// would carry, and why.
/// <para>
/// Effective permissions are the union of: the permissions of the user's
/// legacy roles; published permission sets assigned (active, unexpired) to the
/// user directly or to an active IAM group the user belongs to; and approved,
/// unrevoked, unexpired break-glass grants. Codes that are neither catalog
/// permissions nor in the namespace of an active registered service are
/// dropped, and the result is intersected with every active human permission
/// boundary of the user (a malformed boundary denies everything).
/// </para>
/// </summary>
public static class EffectivePermissionResolver
{
    /// <summary>
    /// Exactly the permissions an OIDC access token of this user carries: the
    /// resolution below plus the control-plane restriction applied to configured
    /// super admins (Identity:SuperAdmin:UserIds).
    /// </summary>
    public static async Task<EffectivePermissionResolution> ResolveTokenPermissionsAsync(
        IApplicationDbContext db,
        IConfiguration configuration,
        Guid userId,
        IEnumerable<string> roleNames,
        ILogger? logger,
        CancellationToken ct)
    {
        var resolution = await ResolveForUserAsync(db, userId, roleNames, logger, ct);
        return IsConfiguredSuperAdmin(configuration, userId)
            ? resolution.WithPrivilegedIdentityBoundary()
            : resolution;
    }

    public static bool IsConfiguredSuperAdmin(IConfiguration configuration, Guid userId) =>
        (configuration.GetSection("Identity:SuperAdmin:UserIds").Get<string[]>() ?? [])
            .Any(id => string.Equals(id, userId.ToString(), StringComparison.OrdinalIgnoreCase));

    public static async Task<EffectivePermissionResolution> ResolveForUserAsync(
        IApplicationDbContext db,
        Guid userId,
        IEnumerable<string> roleNames,
        ILogger? logger,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var names = roleNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var grants = new Dictionary<string, (string Code, List<EffectivePermissionSource> Sources)>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();

        void Add(string? code, EffectivePermissionSource source)
        {
            if (string.IsNullOrWhiteSpace(code)) return;
            if (!grants.TryGetValue(code, out var entry))
            {
                entry = (code, []);
                grants[code] = entry;
                order.Add(code);
            }
            if (!entry.Sources.Contains(source))
                entry.Sources.Add(source);
        }

        // 1. Legacy ASP.NET Identity roles.
        var roles = names.Length == 0
            ? []
            : await db.Roles.AsNoTracking()
                .TagWith("Identity.EffectivePermissions.Roles")
                .Where(role => names.Contains(role.Name!))
                .Select(role => new { role.Id, role.Name })
                .ToListAsync(ct);
        var roleIds = roles.Select(role => role.Id).ToArray();
        var rolePermissions = roleIds.Length == 0
            ? []
            : await db.RolePermissions.AsNoTracking()
                .TagWith("Identity.EffectivePermissions.RolePermissions")
                .Where(link => roleIds.Contains(link.RoleId))
                .Select(link => new { link.RoleId, link.PermissionCode })
                .ToListAsync(ct);
        foreach (var role in roles.OrderBy(role => role.Name, StringComparer.OrdinalIgnoreCase))
            foreach (var code in rolePermissions.Where(link => link.RoleId == role.Id)
                         .Select(link => link.PermissionCode)
                         .Order(StringComparer.Ordinal))
                Add(code, new EffectivePermissionSource(
                    EffectivePermissionSourceKinds.Role, role.Id.ToString("D"), role.Name ?? string.Empty));

        // 2. IAM permission sets, direct and through active groups. Membership is
        // resolved server-side; it is never taken from a client claim.
        var groups = await db.IamGroupMemberships.AsNoTracking()
            .TagWith("Identity.EffectivePermissions.Groups")
            .Where(membership => membership.UserId == userId)
            .Join(db.IamGroups.Where(group => group.IsActive),
                membership => membership.GroupId,
                group => group.Id,
                (_, group) => new { group.Id, group.Key, group.DisplayName })
            .Distinct()
            .ToListAsync(ct);
        var groupIds = groups.Select(group => group.Id).ToArray();
        var assignments = await db.IamPermissionSetAssignments.AsNoTracking()
            .TagWith("Identity.EffectivePermissions.PermissionSets")
            .Where(assignment => assignment.Status == AuthorizationConstants.LifecycleStatuses.Active &&
                (assignment.ExpiresAt == null || assignment.ExpiresAt > now) &&
                ((assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Human && assignment.PrincipalId == userId) ||
                 (assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Group && groupIds.Contains(assignment.PrincipalId))))
            .Join(db.IamPermissionSets.Where(set => set.LifecycleStatus == AuthorizationConstants.LifecycleStatuses.Published),
                assignment => assignment.PermissionSetId,
                set => set.Id,
                (assignment, set) => new
                {
                    assignment.PrincipalType,
                    assignment.PrincipalId,
                    assignment.ExpiresAt,
                    SetId = set.Id,
                    set.Key,
                    set.DisplayName,
                    set.PermissionsJson
                })
            .ToListAsync(ct);
        foreach (var assignment in assignments
                     .OrderBy(item => item.PrincipalType == AuthorizationConstants.PrincipalTypes.Group)
                     .ThenBy(item => item.Key, StringComparer.Ordinal))
        {
            string[] codes;
            try
            {
                codes = JsonSerializer.Deserialize<string[]>(assignment.PermissionsJson) ?? [];
            }
            catch (JsonException)
            {
                if (logger is not null)
                    LogMalformedPermissionSet(logger, assignment.SetId, userId, null);
                continue;
            }

            var group = assignment.PrincipalType == AuthorizationConstants.PrincipalTypes.Group
                ? groups.FirstOrDefault(item => item.Id == assignment.PrincipalId)
                : null;
            var source = new EffectivePermissionSource(
                EffectivePermissionSourceKinds.PermissionSet,
                assignment.SetId.ToString("D"),
                string.IsNullOrWhiteSpace(assignment.DisplayName) ? assignment.Key : assignment.DisplayName,
                group?.Id.ToString("D"),
                group is null ? null : string.IsNullOrWhiteSpace(group.DisplayName) ? group.Key : group.DisplayName,
                assignment.ExpiresAt);
            foreach (var code in codes)
                Add(code, source);
        }

        // 3. Approved break-glass grants.
        var breakGlass = await db.BreakGlassRequests.AsNoTracking()
            .TagWith("Identity.EffectivePermissions.BreakGlass")
            .Where(request => request.SubjectUserId == userId && request.Status == "approved" &&
                request.RevokedAt == null && request.ExpiresAt > now)
            .OrderBy(request => request.ExpiresAt)
            .Select(request => new { request.Id, request.PermissionCode, request.ExpiresAt })
            .ToListAsync(ct);
        foreach (var request in breakGlass)
            Add(request.PermissionCode, new EffectivePermissionSource(
                EffectivePermissionSourceKinds.BreakGlass,
                request.Id.ToString("D"),
                $"Break-glass {request.Id:D}",
                ExpiresAt: request.ExpiresAt));

        var granted = order.Select(code => grants[code]).ToList();
        var removed = new List<RemovedEffectivePermission>();

        // 4. Server catalog: unknown codes never reach a token.
        var registeredPrefixes = await db.IamServiceDefinitions.AsNoTracking()
            .TagWith("Identity.EffectivePermissions.ServicePrefixes")
            .Where(service => service.IsActive)
            .Select(service => service.PermissionPrefix)
            .ToListAsync(ct);
        foreach (var grant in granted.Where(grant => !PermissionCatalogRules.IsValid(grant.Code, registeredPrefixes)).ToArray())
        {
            granted.Remove(grant);
            removed.Add(new RemovedEffectivePermission(grant.Code, grant.Sources,
                new EffectivePermissionRemoval(EffectivePermissionRemovalReasons.Catalog)));
        }

        // 5. Permission boundaries: a hard upper envelope on everything above.
        var boundaries = await db.IamPermissionBoundaries.AsNoTracking()
            .TagWith("Identity.EffectivePermissions.Boundaries")
            .Where(boundary => boundary.IsActive &&
                boundary.PrincipalType == AuthorizationConstants.PrincipalTypes.Human &&
                boundary.PrincipalId == userId)
            .OrderBy(boundary => boundary.CreatedAt)
            .Select(boundary => new { boundary.Id, boundary.AllowedPermissionsJson, boundary.ResourceConstraintsJson })
            .ToListAsync(ct);
        var constraints = new List<string>();
        var appliedBoundaries = new List<Guid>();
        foreach (var boundary in boundaries)
        {
            HashSet<string>? allowed;
            try
            {
                allowed = (JsonSerializer.Deserialize<string[]>(boundary.AllowedPermissionsJson) ?? [])
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                if (logger is not null)
                    LogMalformedPermissionBoundary(logger, boundary.Id, userId, null);
                allowed = null;
            }

            var boundaryId = boundary.Id.ToString("D");
            var reason = allowed is null
                ? EffectivePermissionRemovalReasons.MalformedBoundary
                : EffectivePermissionRemovalReasons.Boundary;
            foreach (var grant in granted.Where(grant => allowed is null || !allowed.Contains(grant.Code)).ToArray())
            {
                granted.Remove(grant);
                removed.Add(new RemovedEffectivePermission(grant.Code, grant.Sources,
                    new EffectivePermissionRemoval(reason, boundaryId)));
            }
            if (allowed is null) continue;
            appliedBoundaries.Add(boundary.Id);
            if (!string.IsNullOrWhiteSpace(boundary.ResourceConstraintsJson))
                constraints.Add(boundary.ResourceConstraintsJson);
        }

        return new EffectivePermissionResolution(
            granted.Select(grant => new EffectivePermissionGrant(grant.Code, grant.Sources.ToArray())).ToArray(),
            removed,
            constraints,
            appliedBoundaries);
    }

    private static readonly Action<ILogger, Guid, Guid, Exception?> LogMalformedPermissionSet =
        LoggerMessage.Define<Guid, Guid>(LogLevel.Warning, new EventId(4101, nameof(LogMalformedPermissionSet)),
            "Ignoring malformed IAM permission set {PermissionSetId} for user {UserId}.");

    private static readonly Action<ILogger, Guid, Guid, Exception?> LogMalformedPermissionBoundary =
        LoggerMessage.Define<Guid, Guid>(LogLevel.Error, new EventId(4102, nameof(LogMalformedPermissionBoundary)),
            "Denying all permissions: permission boundary {BoundaryId} of user {UserId} is malformed.");
}
