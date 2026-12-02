using System.Security.Claims;
using System.Text.Json;
using His.Hope.Authorization;
using His.Hope.Contracts.Identity;
using His.Hope.Contracts;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.IdentityService.Application.Authorization;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.Infrastructure.Audit;
using His.Hope.Infrastructure.Security;
using His.Hope.SharedKernel.Authorization;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Dedicated Identity Workbench resource handlers. These routes are intentionally
/// separate from the legacy aggregate projections so each menu has a stable API
/// boundary, permission and audit contract.
/// </summary>
public static class IdentityWorkbenchDedicatedEndpoints
{
    public static void MapIdentityWorkbenchDedicatedEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/workload-sessions", async (
            IdentityDbContext db,
            IWorkloadSessionStore sessions,
            HttpContext http,
            CancellationToken ct) =>
        {
            var filter = IamTenantHttpContext.RequireFilter(http);

            var rolesQuery = db.IamWorkloadRoles.AsNoTracking().Where(role => role.IsActive);
            if (filter.AllowedScopeIds is not null)
                rolesQuery = rolesQuery.Where(role => filter.AllowedScopeIds.Contains(role.ScopeId));

            var roles = await rolesQuery.OrderBy(role => role.Key).ToListAsync(ct);
            var rows = new List<object>();
            foreach (var role in roles)
            {
                foreach (var session in await sessions.ListAsync(role.Audience, ct))
                    rows.Add(new { workloadRoleId = role.Id, workloadRoleKey = role.Key, audience = role.Audience, sessionId = session.SessionId, issuedAt = session.IssuedAt, expiresAt = session.ExpiresAt, active = session.ExpiresAt > DateTime.UtcNow });
            }
            return Results.Ok(new { schemaVersion = "iam-workload-sessions.v1", evaluatedAt = DateTime.UtcNow, sessions = rows });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminRolesRead)
            .WithTenantReadScope(HisHopePermissions.Admin.RolesRead);

        group.MapDelete("/workload-sessions/{workloadRoleId:guid}/{sessionId}", async (Guid workloadRoleId, string sessionId, IdentityDbContext db, IWorkloadSessionStore sessions, HttpContext http, CancellationToken ct) =>
        {
            var filter = IamTenantHttpContext.RequireFilter(http);

            var role = await db.IamWorkloadRoles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == workloadRoleId, ct);
            if (role is null) return Results.NotFound("workload_role_not_found");
            if (IamTenantAccessGuard.EnsureScopeAccess(role.ScopeId, filter) is { } scopeError) return scopeError;
            var revoked = await sessions.RevokeAsync(role.Audience, sessionId, ct);
            if (!revoked) return Results.NotFound("workload_session_not_found");
            await AdminAudit.LogAuthorizationChangeAsync(db, http, "IAM_WORKLOAD_SESSION_REVOKE", "IamWorkloadSession", $"{workloadRoleId:D}:{sessionId}", "Workload session revoked.", sessionId, "revoked", ct);
            return Results.NoContent();
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminRolesWrite)
            .WithTenantMutationScope();

        group.MapGet("/revocations", async (IdentityDbContext db, HttpContext http, int? limit, CancellationToken ct) =>
        {
            var filter = IamTenantHttpContext.RequireFilter(http);

            var take = Math.Clamp(limit ?? 100, 1, 500);
            var items = await db.AuditLogs.AsNoTracking()
                .Where(x => x.Action.Contains("REVOKE") || x.Action.Contains("REVOCATION"))
                .WhereTenantActor(db, filter.AllowedTenantKeys)
                .OrderByDescending(x => x.Timestamp).Take(take)
                .Select(x => new { id = x.Id, action = x.Action, resourceType = x.ResourceType, resourceId = x.ResourceId, userId = x.UserId, reason = x.Details, occurredAt = x.Timestamp, correlationId = x.CorrelationId })
                .ToListAsync(ct);
            return Results.Ok(new { schemaVersion = "iam-revocations.v1", evaluatedAt = DateTime.UtcNow, revocations = items });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminSessionsRead)
            .WithTenantReadScope(HisHopePermissions.Admin.SessionsRead);

        group.MapPost("/revocations", async (RevocationRequest request, IdentityDbContext db, ITokenBlacklistService blacklist, HttpContext http, CancellationToken ct) =>
        {
            if (request.PrincipalId == Guid.Empty || string.IsNullOrWhiteSpace(request.Reason))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["revocation"] = ["principalId and reason are required."] });
            var principal = request.PrincipalType?.Trim().ToLowerInvariant() ?? "human";
            if (principal is not ("human" or "workload")) return Results.ValidationProblem(new Dictionary<string, string[]> { ["principalType"] = ["principalType must be human or workload."] });

            var filter = IamTenantHttpContext.RequireFilter(http);

            var subject = request.PrincipalId.ToString("D");
            if (principal == "workload")
            {
                var role = await db.IamWorkloadRoles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.PrincipalId, ct);
                if (role is null) return Results.NotFound("workload_role_not_found");
                if (IamTenantAccessGuard.EnsureScopeAccess(role.ScopeId, filter) is { } scopeError) return scopeError;
                subject = role.Audience;
            }
            else if (!await db.Users.AnyAsync(x => x.Id == request.PrincipalId, ct)) return Results.NotFound("user_not_found");
            else if (await IamTenantAccessGuard.EnsureUserAccessAsync(db, request.PrincipalId, filter, ct) is { } userError) return userError;
            await blacklist.RevokeAllUserTokensAsync(subject, ct);
            await AdminAudit.LogAuthorizationChangeAsync(db, http, "IAM_REVOCATION_CREATE", "IamRevocation", request.PrincipalId.ToString("D"), request.Reason.Trim(), null, JsonSerializer.Serialize(new { principalType = principal, subject, actor = http.User.FindFirstValue(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Subject) }), ct);
            return Results.Ok(new { schemaVersion = "iam-revocation.v1", principalId = request.PrincipalId, principalType = principal, subject, revokedAt = DateTime.UtcNow });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminSessionsRevoke)
            .WithTenantMutationScope();

        group.MapGet("/analyzer/effective-access/{principalId:guid}", async (Guid principalId, IdentityDbContext db, IConfiguration configuration, ILoggerFactory loggers, HttpContext http, CancellationToken ct) =>
        {
            var filter = IamTenantHttpContext.RequireFilter(http);

            var isHuman = await db.Users.AsNoTracking().AnyAsync(x => x.Id == principalId && x.IsActive, ct);
            var workloadRole = isHuman
                ? null
                : await db.IamWorkloadRoles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == principalId && x.IsActive, ct);
            if (!isHuman && workloadRole is null) return Results.NotFound("principal_not_found");
            if (isHuman)
            {
                if (await IamTenantAccessGuard.EnsureUserAccessAsync(db, principalId, filter, ct) is { } userError) return userError;
            }
            else if (IamTenantAccessGuard.EnsureScopeAccess(workloadRole!.ScopeId, filter) is { } scopeError) return scopeError;

            if (isHuman)
            {
                // Humans: exactly what an access token of this user carries, from the
                // resolver the token builder uses, with the source of every permission.
                var roles = await UserRoleNamesAsync(db, principalId, ct);
                var resolution = await EffectivePermissionResolver.ResolveTokenPermissionsAsync(
                    db, configuration, principalId, roles, loggers.CreateLogger(EffectiveAccessLogCategory), ct);
                return Results.Ok(new
                {
                    schemaVersion = "iam-effective-access.v1",
                    principalId,
                    principalType = AuthorizationConstants.PrincipalTypes.Human,
                    permissions = resolution.Permissions.Order(StringComparer.Ordinal).ToArray(),
                    roles,
                    grants = resolution.Granted.OrderBy(grant => grant.Code, StringComparer.Ordinal).ToArray(),
                    removed = resolution.Removed.OrderBy(item => item.Code, StringComparer.Ordinal).ToArray(),
                    boundaryIds = resolution.AppliedBoundaryIds,
                    evaluatedAt = DateTime.UtcNow
                });
            }

            var assignments = await db.IamPermissionSetAssignments.AsNoTracking().Where(x => x.PrincipalId == principalId && x.Status == "active" && (x.ExpiresAt == null || x.ExpiresAt > DateTime.UtcNow)).Join(db.IamPermissionSets.Where(x => x.LifecycleStatus == AuthorizationConstants.LifecycleStatuses.Published), x => x.PermissionSetId, x => x.Id, (assignment, set) => new { set.Id, set.Key, set.DisplayName, set.PermissionsJson, assignment.ExpiresAt }).ToListAsync(ct);
            var workloadGrants = assignments
                .SelectMany(set => (JsonSerializer.Deserialize<string[]>(set.PermissionsJson) ?? []).Select(code => (code, source: new EffectivePermissionSource(
                    EffectivePermissionSourceKinds.PermissionSet, set.Id.ToString("D"),
                    string.IsNullOrWhiteSpace(set.DisplayName) ? set.Key : set.DisplayName, ExpiresAt: set.ExpiresAt))))
                .GroupBy(item => item.code, StringComparer.Ordinal)
                .OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => new EffectivePermissionGrant(item.Key, item.Select(value => value.source).Distinct().ToArray()))
                .ToArray();
            return Results.Ok(new
            {
                schemaVersion = "iam-effective-access.v1",
                principalId,
                principalType = AuthorizationConstants.PrincipalTypes.Workload,
                permissions = workloadGrants.Select(grant => grant.Code).ToArray(),
                roles = Array.Empty<string>(),
                grants = workloadGrants,
                removed = Array.Empty<RemovedEffectivePermission>(),
                boundaryIds = Array.Empty<Guid>(),
                evaluatedAt = DateTime.UtcNow
            });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminPolicySimulate)
            .WithTenantReadScope(HisHopePermissions.Admin.PolicySimulate);

        group.MapPost("/analyzer/policy-simulator", async (PolicySimulationRequest request, IdentityDbContext db, IConfiguration configuration, ILoggerFactory loggers, HttpContext http, CancellationToken ct) =>
        {
            if (request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.PermissionCode)) return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidUserPermissionRequest });

            var filter = IamTenantHttpContext.RequireFilter(http);
            if (await IamTenantAccessGuard.EnsureUserAccessAsync(db, request.UserId, filter, ct) is { } userError) return userError;
            var permissionCode = request.PermissionCode.Trim().ToLowerInvariant();
            // A disabled account cannot obtain a token, so nothing is allowed.
            var userActive = await db.Users.AsNoTracking().AnyAsync(x => x.Id == request.UserId && x.IsActive, ct);
            var roles = await UserRoleNamesAsync(db, request.UserId, ct);
            var resolution = await EffectivePermissionResolver.ResolveTokenPermissionsAsync(
                db, configuration, request.UserId, roles, loggers.CreateLogger(EffectiveAccessLogCategory), ct);
            var grant = resolution.Granted.FirstOrDefault(item => string.Equals(item.Code, permissionCode, StringComparison.OrdinalIgnoreCase));
            var removedGrants = resolution.Removed.Where(item => string.Equals(item.Code, permissionCode, StringComparison.OrdinalIgnoreCase)).ToArray();
            var allowed = userActive && grant is not null;
            var decision = !userActive ? "user-inactive"
                : grant is not null ? "granted"
                : removedGrants.Length > 0 ? "removed"
                : "not-granted";
            return Results.Ok(new
            {
                schemaVersion = "iam-policy-simulation.v1",
                request.UserId,
                permissionCode,
                allowed,
                decision,
                sources = grant?.Sources ?? removedGrants.FirstOrDefault()?.Sources ?? [],
                removedBy = removedGrants.Select(item => item.RemovedBy).ToArray(),
                evaluatedAt = DateTime.UtcNow
            });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminPolicySimulate)
            .WithTenantReadScope(HisHopePermissions.Admin.PolicySimulate);

        group.MapPost("/analyzer/access-diff", (AccessDiffRequest request) =>
        {
            var before = (request.Before ?? []).Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToHashSet(StringComparer.Ordinal);
            var after = (request.After ?? []).Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0).ToHashSet(StringComparer.Ordinal);
            return Results.Ok(new { schemaVersion = "iam-access-diff.v1", added = after.Except(before).Order().ToArray(), removed = before.Except(after).Order().ToArray(), unchanged = before.Intersect(after).Order().ToArray(), evaluatedAt = DateTime.UtcNow });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminPolicySimulate);

        group.MapGet("/analyzer/unused-permissions", async (IdentityDbContext db, HttpContext http, CancellationToken ct) =>
        {
            _ = IamTenantHttpContext.RequireFilter(http);

            var used = await db.RolePermissions.AsNoTracking().Select(x => x.PermissionCode).Distinct().ToListAsync(ct);
            var sets = await db.IamPermissionSets.AsNoTracking().Where(x => x.LifecycleStatus == AuthorizationConstants.LifecycleStatuses.Published).Select(x => x.PermissionsJson).ToListAsync(ct);
            used.AddRange(sets.SelectMany(x => JsonSerializer.Deserialize<string[]>(x) ?? []));
            var unused = HisHopePermissions.All.Except(used, StringComparer.Ordinal).Order().ToArray();
            return Results.Ok(new { schemaVersion = "iam-unused-permissions.v1", unusedPermissions = unused, count = unused.Length, evaluatedAt = DateTime.UtcNow });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminPolicySimulate)
            .WithTenantReadScope(HisHopePermissions.Admin.PolicySimulate);

        group.MapGet("/audit-integrations", async (IdentityDbContext db, IConfiguration configuration, CancellationToken ct) =>
        {
            var pendingSignals = await db.SecuritySignalOutbox.CountAsync(x => x.DispatchedAt == null, ct);
            var lastAudit = await db.AuditLogs.AsNoTracking().OrderByDescending(x => x.Timestamp).Select(x => (DateTime?)x.Timestamp).FirstOrDefaultAsync(ct);
            return Results.Ok(new { schemaVersion = "iam-audit-integrations.v1", evaluatedAt = DateTime.UtcNow, audit = new { appendOnly = configuration.GetValue("AUDIT_APPEND_ONLY", true), redactionEnabled = configuration.GetValue("AUDIT_REDACTION_ENABLED", true), lastEventAt = lastAudit }, ssf = new { enabled = configuration.GetValue("SSF_ENABLED", configuration.GetValue("SecuritySignals:Enabled", false)), pending = pendingSignals } });
        }).RequireAuthorization(AuthorizationPolicyNames.Permissions.AdminSettingsRead);
    }

    private const string EffectiveAccessLogCategory = "His.Hope.IdentityService.EffectiveAccess";

    private static async Task<string[]> UserRoleNamesAsync(IdentityDbContext db, Guid userId, CancellationToken ct) =>
        await db.UserRoles.AsNoTracking()
            .Where(link => link.UserId == userId)
            .Join(db.Roles, link => link.RoleId, role => role.Id, (_, role) => role.Name!)
            .OrderBy(name => name)
            .ToArrayAsync(ct);

    public sealed record RevocationRequest(Guid PrincipalId, string? PrincipalType, string Reason);
    public sealed record PolicySimulationRequest(Guid UserId, string PermissionCode);
    public sealed record AccessDiffRequest(IReadOnlyCollection<string>? Before, IReadOnlyCollection<string>? After);
}
