using System.Security.Claims;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.Assurance;
using His.Hope.IdentityService.Application.Conglomerate;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Database Access for people (openship docs/security/db-access-design.md, part A): catalog, requests,
/// four-eyes approvals by the section 4 matrix, revocation, column masking rules (four-eyes changes)
/// and the statement audit view. The SQL console BFF is in <see cref="DbAccessConsoleEndpoints"/>,
/// the gateway's workload API in <see cref="DbAccessGatewayEndpoints"/>.
/// </summary>
public static class DbAccessEndpoints
{
    public const string GrantResourceType = "DbAccessGrant";
    public const string DatabaseResourceType = "DbAccessDatabase";
    public const string ClassificationResourceType = "DbColumnClassification";
    private const int ListLimit = 200;

    /// <summary>Maps on the human /api/v1/admin group (operator portal); roles are checked per handler.</summary>
    public static void MapDbAccessEndpoints(this RouteGroupBuilder admin)
    {
        var group = admin.MapGroup("/db-access").RequireOperatorPortal();
        group.MapGet("/catalog", GetCatalog);
        group.MapPost("/catalog", AddDatabase);
        group.MapPut("/catalog/{id:guid}", UpdateDatabase);
        group.MapGet("/grants", ListGrants);
        group.MapPost("/grants", CreateGrant);
        group.MapPost("/grants/{id:guid}/approve", (Guid id, DecisionRequest? request, HttpContext http, IdentityDbContext db,
                IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct) =>
            DecideAsync(id, DbAccessApproval.DecisionApprove, request, http, db, options, clock, loggers, ct));
        group.MapPost("/grants/{id:guid}/reject", (Guid id, DecisionRequest? request, HttpContext http, IdentityDbContext db,
                IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct) =>
            DecideAsync(id, DbAccessApproval.DecisionReject, request, http, db, options, clock, loggers, ct));
        group.MapPost("/grants/{id:guid}/revoke", RevokeGrant);
        group.MapGet("/column-classification", ListClassification);
        group.MapGet("/column-classification/changes", ListClassificationChanges);
        group.MapPost("/column-classification/changes", ProposeClassificationChange);
        group.MapPost("/column-classification/changes/{id:guid}/approve", (Guid id, HttpContext http, IdentityDbContext db,
                IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, CancellationToken ct) =>
            DecideClassificationChangeAsync(id, approve: true, http, db, options, clock, ct));
        group.MapPost("/column-classification/changes/{id:guid}/reject", (Guid id, HttpContext http, IdentityDbContext db,
                IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, CancellationToken ct) =>
            DecideClassificationChangeAsync(id, approve: false, http, db, options, clock, ct));
        group.MapGet("/audit", ListAudit);
    }

    // ── DTOs ────────────────────────────────────────────────────────────────

    public sealed record LevelPolicyDto(
        string Level, bool Allowed, int RequiredApprovals, int MaxMinutes, bool RequiresTicket, bool RequiresPasskey,
        bool BreakGlass, bool SelfService);

    /// <param name="TenantRls">The database isolates tenants with RLS (section 20): a grant may name a tenant.</param>
    /// <param name="CrossTenantPolicies">On a tenant-RLS database, what a grant WITHOUT a tenant needs; null otherwise.</param>
    public sealed record DatabaseDto(
        Guid Id, string Name, string DisplayName, string? Service, string DataClass, string ApproverGroupKey, bool IsActive,
        IReadOnlyList<LevelPolicyDto> Policies, GrantDto? MyOpenGrant, bool TenantRls = false,
        IReadOnlyList<LevelPolicyDto>? CrossTenantPolicies = null);

    /// <summary>An active tenant the caller may act for (a tenant-scoped grant may name it).</summary>
    public sealed record TenantOptionDto(string Key, string DisplayName);

    public sealed record CatalogResponse(
        bool Enabled, bool ExportEnabled, bool IsApprover, bool IsSuperAdmin, bool IsReader, IReadOnlyList<DatabaseDto> Databases,
        IReadOnlyList<TenantOptionDto>? Tenants = null);

    public sealed record DatabaseRequest(
        string? Name, string? DisplayName, string? Service, string? DataClass, string? ApproverGroupKey, bool? IsActive,
        bool? TenantRls = null);

    /// <param name="TenantKey">Optional tenant (section 20); only on a tenant-RLS database, never with ddl.</param>
    public sealed record CreateGrantRequest(
        Guid DatabaseId, string? Level, int DurationMinutes, string? Reason, string? TicketRef, bool Export,
        string? TenantKey = null);

    public sealed record DecisionRequest(string? Comment);

    public sealed record RevokeRequest(string? Reason);

    public sealed record ApprovalDto(string ApproverEmail, string Decision, string? Comment, bool WithPasskey, DateTime DecidedAt);

    public sealed record GrantDto(
        Guid Id, Guid DatabaseId, string Db, string DataClass, string Level, bool Export, string Reason, string? TicketRef,
        int DurationMinutes, int RequiredApprovals, bool RequiresPasskey, bool BreakGlass, string ApproverGroupKey,
        string Status, Guid RequestedBy, string RequestedByEmail, DateTime RequestedAt, DateTime PendingUntil,
        DateTime? ActivatedAt, DateTime? ExpiresAt, string? ClosedByEmail, DateTime? ClosedAt, string? CloseReason,
        IReadOnlyList<ApprovalDto> Approvals, bool RequestedByMe, bool CanDecide, int RemainingMinutes,
        string? TenantKey = null, bool CrossTenant = false);

    public sealed record ClassificationDto(
        Guid Id, string Db, string Schema, string Table, string Column, string Label, string Mask, DateTime ChangedAt, string ChangedByEmail);

    public sealed record ClassificationChangeRequest(
        string? Action, string? Db, string? Schema, string? Table, string? Column, string? Label, string? Mask, string? Reason);

    public sealed record ClassificationChangeDto(
        Guid Id, string Action, string Db, string Schema, string Table, string Column, string? Label, string? Mask, string Reason,
        string Status, string RequestedByEmail, DateTime RequestedAt, string? DecidedByEmail, DateTime? DecidedAt,
        bool RequestedByMe);

    public sealed record AuditDto(
        Guid Id, DateTime Time, string GrantId, string UserId, string? Email, string Db, string Level, string Source,
        string? SourceReason, string? StatementFingerprint, string? StatementNormalized, string StatementSha256,
        long RowsReturned, long RowsAffected, long DurationMs, string Outcome, string? BlockReason, bool Masked, string? ExportSha256,
        string? TenantKey = null);

    // ── Catalog ─────────────────────────────────────────────────────────────

    public static async Task<IResult> GetCatalog(
        HttpContext http, IdentityDbContext db, IOptionsMonitor<DbAccessOptions> options, IConglomerateTenantRegistry registry,
        TimeProvider clock, CancellationToken ct)
    {
        var settings = options.CurrentValue;
        var now = clock.GetUtcNow().UtcDateTime;
        await ExpireStaleAsync(db, now, ct);
        if (CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var groups = await GroupKeysAsync(db, me, ct);
        var isReader = groups.Contains(settings.ReaderGroupKey);
        var superAdmin = IsSuperAdmin(http.User);
        var databases = await db.DbAccessDatabases.AsNoTracking()
            .Where(item => item.IsActive || superAdmin)
            .OrderBy(item => item.DisplayName).ToListAsync(ct);
        var open = await db.DbAccessGrants.AsNoTracking()
            .Where(item => item.RequestedBy == me &&
                           (item.Status == DbAccessGrant.StatusPending || item.Status == DbAccessGrant.StatusActive))
            .ToListAsync(ct);
        var approvals = await ApprovalsByGrantAsync(db, open.Select(item => item.Id).ToArray(), ct);

        var items = databases.Select(item =>
        {
            var policies = DbAccessPolicy.Levels.Select(level =>
            {
                var requirement = DbAccessPolicy.Evaluate(item.DataClass, level, isReader);
                return new LevelPolicyDto(level, requirement.Allowed, requirement.RequiredApprovals, requirement.MaxMinutes,
                    requirement.RequiresTicket, requirement.RequiresPasskey, requirement.BreakGlass, requirement.SelfService);
            }).ToArray();
            var tenantRls = item.TenantRls == true;
            var crossTenant = tenantRls
                ? DbAccessPolicy.Levels.Select(level =>
                {
                    var requirement = DbAccessPolicy.ForTenantScope(DbAccessPolicy.Evaluate(item.DataClass, level, isReader),
                        tenantRls: true, hasTenantKey: false);
                    return new LevelPolicyDto(level, requirement.Allowed, requirement.RequiredApprovals, requirement.MaxMinutes,
                        requirement.RequiresTicket, requirement.RequiresPasskey, requirement.BreakGlass, requirement.SelfService);
                }).ToArray()
                : null;
            var mine = open.FirstOrDefault(grant => grant.DatabaseId == item.Id);
            return new DatabaseDto(item.Id, item.Name, item.DisplayName, item.Service, item.DataClass,
                item.ApproverGroupKey ?? settings.ApproverGroupKey, item.IsActive, policies,
                mine is null ? null : ToDto(mine, approvals.GetValueOrDefault(mine.Id) ?? [], me, false, now),
                tenantRls, crossTenant);
        }).ToArray();
        var isApprover = groups.Any(key => key == settings.ApproverGroupKey || key.StartsWith(DbAccessPolicy.ApproverGroupPrefix, StringComparison.Ordinal));
        var tenants = items.Any(item => item.TenantRls) ? await ActableTenantsAsync(db, http.User, registry, ct) : [];
        return Results.Ok(new CatalogResponse(settings.Enabled, settings.ExportEnabled, isApprover, superAdmin, isReader, items, tenants));
    }

    public static async Task<IResult> AddDatabase(
        DatabaseRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!IsSuperAdmin(http.User))
            return Problem(StatusCodes.Status403Forbidden, "db_access_super_admin_required", "Only a super admin can change the database catalog.");
        if (StepUpAuthenticationGuard.RequireFreshMfa(http) is { } stepUp)
            return stepUp;
        var name = request.Name?.Trim() ?? string.Empty;
        var errors = ValidateDatabase(request, requireName: true);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        if (await db.DbAccessDatabases.AnyAsync(item => item.Name == name, ct))
            return Problem(StatusCodes.Status409Conflict, "db_access_database_exists", $"Database '{name}' is already in the catalog.");
        if (await ResolveActorAsync(http, db, ct) is not { } actor)
            return Results.Forbid();
        var item = new DbAccessDatabase
        {
            Id = Guid.NewGuid(), Name = name, DisplayName = request.DisplayName!.Trim(), Service = Blank(request.Service),
            DataClass = request.DataClass!, ApproverGroupKey = Blank(request.ApproverGroupKey), IsActive = request.IsActive ?? true,
            TenantRls = request.TenantRls ?? false,
            AddedAt = clock.GetUtcNow().UtcDateTime, AddedByEmail = actor.Email,
        };
        db.DbAccessDatabases.Add(item);
        await db.SaveChangesAsync(ct);
        await AdminAudit.LogAuthorizationChangeAsync(db, http, "DB_ACCESS_DATABASE_ADD", DatabaseResourceType, item.Id.ToString("D"),
            $"Database '{name}' ({item.DataClass}) added to the access catalog.", null, JsonSerializer.Serialize(item), ct);
        return Results.Created($"{IdentityApiRoutes.Admin}/db-access/catalog/{item.Id:D}", new { item.Id, item.Name });
    }

    public static async Task<IResult> UpdateDatabase(
        Guid id, DatabaseRequest request, HttpContext http, IdentityDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!IsSuperAdmin(http.User))
            return Problem(StatusCodes.Status403Forbidden, "db_access_super_admin_required", "Only a super admin can change the database catalog.");
        if (StepUpAuthenticationGuard.RequireFreshMfa(http) is { } stepUp)
            return stepUp;
        var errors = ValidateDatabase(request, requireName: false);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        var item = await db.DbAccessDatabases.FirstOrDefaultAsync(row => row.Id == id, ct);
        if (item is null)
            return Problem(StatusCodes.Status404NotFound, "db_access_database_not_found", "The database is not in the catalog.");
        if (await ResolveActorAsync(http, db, ct) is not { } actor)
            return Results.Forbid();
        var before = JsonSerializer.Serialize(item);
        item.DisplayName = request.DisplayName!.Trim();
        item.Service = Blank(request.Service);
        item.DataClass = request.DataClass!;
        item.ApproverGroupKey = Blank(request.ApproverGroupKey);
        item.IsActive = request.IsActive ?? item.IsActive;
        item.TenantRls = request.TenantRls ?? item.TenantRls;
        item.ChangedAt = clock.GetUtcNow().UtcDateTime;
        item.ChangedByEmail = actor.Email;
        await db.SaveChangesAsync(ct);
        // Open grants keep the policy (and tenant scope) they were approved under; a new label or tenant-RLS
        // flag applies to new requests.
        await AdminAudit.LogAuthorizationChangeAsync(db, http, "DB_ACCESS_DATABASE_UPDATE", DatabaseResourceType, id.ToString("D"),
            $"Database '{item.Name}' catalog entry changed.", before, JsonSerializer.Serialize(item), ct);
        return Results.Ok(new { item.Id, item.Name });
    }

    private static Dictionary<string, string[]> ValidateDatabase(DatabaseRequest request, bool requireName)
    {
        var errors = new Dictionary<string, string[]>();
        if (requireName && !DbAccessPolicy.IsValidDbName(request.Name?.Trim()))
            errors["name"] = ["Use the Postgres database name (lower-case letters, digits, '_')."];
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 128)
            errors["displayName"] = ["A display name of at most 128 characters is required."];
        if (request.Service is { Length: > 128 })
            errors["service"] = ["At most 128 characters."];
        if (request.DataClass is null || !DbAccessPolicy.DataClasses.Contains(request.DataClass))
            errors["dataClass"] = ["Choose public, internal, sensitive or secret (2.8 label)."];
        if (!string.IsNullOrWhiteSpace(request.ApproverGroupKey) && !DbAccessPolicy.IsValidApproverGroup(request.ApproverGroupKey.Trim()))
            errors["approverGroupKey"] = ["Use openship-db-approvers or openship-db-approvers-<name>."];
        return errors;
    }

    // ── Grants ──────────────────────────────────────────────────────────────

    public static async Task<IResult> ListGrants(
        string? scope, HttpContext http, IdentityDbContext db, IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await ExpireStaleAsync(db, now, ct);
        if (CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var settings = options.CurrentValue;
        var groups = await GroupKeysAsync(db, me, ct);
        var superAdmin = IsSuperAdmin(http.User);
        var query = db.DbAccessGrants.AsNoTracking();
        switch (scope ?? "mine")
        {
            case "mine":
                query = query.Where(item => item.RequestedBy == me);
                break;
            case "approvals":
                var approverGroups = groups.ToArray();
                query = query.Where(item => item.Status == DbAccessGrant.StatusPending && item.RequestedBy != me &&
                                            approverGroups.Contains(item.ApproverGroupKey) &&
                                            !db.DbAccessApprovals.Any(approval => approval.GrantId == item.Id && approval.ApproverId == me));
                break;
            case "all":
                if (!superAdmin && !IsApproverOfAny(groups, settings))
                    return Problem(StatusCodes.Status403Forbidden, "db_access_approver_required", "Only approvers and super admins see every grant.");
                break;
            default:
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["scope"] = ["Use mine, approvals or all."] });
        }
        var grants = await query.OrderByDescending(item => item.RequestedAt).Take(ListLimit).ToListAsync(ct);
        var approvals = await ApprovalsByGrantAsync(db, grants.Select(item => item.Id).ToArray(), ct);
        return Results.Ok(grants.Select(item =>
        {
            var decided = approvals.GetValueOrDefault(item.Id) ?? [];
            var canDecide = item.Status == DbAccessGrant.StatusPending && item.RequestedBy != me &&
                            groups.Contains(item.ApproverGroupKey) && decided.All(approval => approval.ApproverId != me);
            return ToDto(item, decided, me, canDecide, now);
        }).ToArray());
    }

    public static async Task<IResult> CreateGrant(
        CreateGrantRequest request, HttpContext http, IdentityDbContext db, IOptionsMonitor<DbAccessOptions> options,
        IConglomerateTenantRegistry registry, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        var settings = options.CurrentValue;
        if (!settings.Enabled)
            return Disabled();
        if (StepUpAuthenticationGuard.RequireFreshMfa(http, DbAccessPolicy.FreshMfaMinutes) is { } stepUp)
            return stepUp;
        if (await ResolveActorAsync(http, db, ct) is not { } actor)
            return Results.Forbid();
        var database = await db.DbAccessDatabases.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.DatabaseId && item.IsActive, ct);
        if (database is null)
            return Problem(StatusCodes.Status404NotFound, "db_access_database_not_found", "The database is not in the catalog.");
        var groups = await GroupKeysAsync(db, actor.Id, ct);
        var level = request.Level?.Trim();
        var requirement = level is null ? null : DbAccessPolicy.Evaluate(database.DataClass, level, groups.Contains(settings.ReaderGroupKey));
        // Section 20: without a tenant, a grant on a tenant-RLS database spans every tenant (break-glass).
        var tenantRls = database.TenantRls == true;
        var tenantKey = Blank(request.TenantKey);
        if (requirement is not null)
            requirement = DbAccessPolicy.ForTenantScope(requirement, tenantRls, tenantKey is not null);
        var errors = DbAccessPolicy.ValidateRequest(level, request.DurationMinutes, request.Reason, request.TicketRef, request.Export,
            requirement, settings.ExportEnabled);
        if (DbAccessPolicy.ValidateTenantKey(tenantKey, level, tenantRls) is { } tenantError)
            errors["tenantKey"] = [tenantError];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        if (requirement is not { Allowed: true })
            return Problem(StatusCodes.Status403Forbidden, "db_access_level_not_allowed", requirement?.DeniedReason ?? "Not allowed.");
        if (tenantKey is not null)
        {
            // Same tenant scope resolution as the IAM endpoints: only an active tenant the caller may act for.
            var tenant = (await ActableTenantsAsync(db, http.User, registry, ct))
                .FirstOrDefault(item => string.Equals(item.Key, tenantKey, StringComparison.OrdinalIgnoreCase));
            if (tenant is null)
                return Problem(StatusCodes.Status403Forbidden, "db_access_tenant_not_allowed",
                    "You cannot act for this tenant, or it is not an active tenant.");
            tenantKey = tenant.Key;
        }
        if (requirement.RequiresPasskey && !HasFreshPasskey(http.User))
            return PasskeyRequired();

        var now = clock.GetUtcNow().UtcDateTime;
        await ExpireStaleAsync(db, now, ct);
        // One open grant per (person, database); an expired grant is never silently extended.
        if (await db.DbAccessGrants.AnyAsync(item => item.RequestedBy == actor.Id && item.DatabaseId == database.Id &&
                (item.Status == DbAccessGrant.StatusPending || item.Status == DbAccessGrant.StatusActive), ct))
            return Problem(StatusCodes.Status409Conflict, "db_access_grant_open",
                "You already have an open request or grant on this database; revoke it first.");

        var grant = new DbAccessGrant
        {
            Id = Guid.NewGuid(), DatabaseId = database.Id, DbName = database.Name, DataClass = database.DataClass, Level = level!,
            TenantKey = tenantKey, CrossTenant = tenantRls && tenantKey is null,
            Export = request.Export, Reason = request.Reason!.Trim(), TicketRef = Blank(request.TicketRef),
            DurationMinutes = request.DurationMinutes, RequiredApprovals = requirement.RequiredApprovals,
            RequiresPasskey = requirement.RequiresPasskey, BreakGlass = requirement.BreakGlass,
            ApproverGroupKey = database.ApproverGroupKey ?? settings.ApproverGroupKey,
            Status = DbAccessGrant.StatusPending, RequestedBy = actor.Id, RequestedByEmail = actor.Email, RequestedAt = now,
            PendingUntil = now.AddMinutes(Math.Clamp(settings.PendingTtlMinutes, 5, 24 * 60)),
        };
        if (requirement.SelfService)
            Activate(grant, now);
        db.DbAccessGrants.Add(grant);
        await db.SaveChangesAsync(ct);
        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDbAccessGrant(grant.Level, "requested");
        if (requirement.SelfService)
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDbAccessGrant(grant.Level, "approved");
        await AdminAudit.LogAuthorizationChangeAsync(db, http,
            requirement.SelfService ? "DB_ACCESS_GRANT_SELF_SERVICE" : "DB_ACCESS_GRANT_REQUEST", GrantResourceType,
            grant.Id.ToString("D"), grant.Reason, null, Snapshot(grant), ct);
        if (grant.BreakGlass)
            LogBreakGlass(loggers, "requested", grant, actor.Email);
        return Results.Created($"{IdentityApiRoutes.Admin}/db-access/grants/{grant.Id:D}", ToDto(grant, [], actor.Id, false, now));
    }

    public static async Task<IResult> DecideAsync(
        Guid id, string decision, DecisionRequest? request, HttpContext http, IdentityDbContext db,
        IOptionsMonitor<DbAccessOptions> options, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        // Approvers need MFA within 15 minutes (a passkey for privileged accounts, and on secret databases).
        if (StepUpAuthenticationGuard.RequireFreshMfa(http, DbAccessPolicy.FreshMfaMinutes) is { } stepUp)
            return stepUp;
        if (await ResolveActorAsync(http, db, ct) is not { } approver)
            return Results.Forbid();
        var comment = Blank(request?.Comment);
        if (comment is { Length: > 500 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["comment"] = ["At most 500 characters."] });
        var now = clock.GetUtcNow().UtcDateTime;
        await ExpireStaleAsync(db, now, ct);
        var grant = await db.DbAccessGrants.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (grant is null)
            return Problem(StatusCodes.Status404NotFound, "db_access_grant_not_found", "The grant does not exist.");
        if (grant.RequestedBy == approver.Id)
            // SECURITY (four-eyes): the requester never approves or rejects their own request.
            return Problem(StatusCodes.Status403Forbidden, "db_access_self_approval", "Another approver must decide this request.");
        if (grant.Status != DbAccessGrant.StatusPending)
            return Problem(StatusCodes.Status409Conflict, "db_access_not_pending", "The request is no longer pending.");
        if (!await IsInGroupAsync(db, approver.Id, grant.ApproverGroupKey, ct))
            return Problem(StatusCodes.Status403Forbidden, "db_access_not_approver", $"Only members of {grant.ApproverGroupKey} can decide this request.");
        var withPasskey = HasFreshPasskey(http.User);
        if (grant.RequiresPasskey && !withPasskey)
            return PasskeyRequired();
        if (await db.DbAccessApprovals.AnyAsync(item => item.GrantId == id && item.ApproverId == approver.Id, ct))
            return Problem(StatusCodes.Status409Conflict, "db_access_already_decided", "You already decided this request.");

        var before = Snapshot(grant);
        db.DbAccessApprovals.Add(new DbAccessApproval
        {
            Id = Guid.NewGuid(), GrantId = id, ApproverId = approver.Id, ApproverEmail = approver.Email, Decision = decision,
            Comment = comment, WithPasskey = withPasskey, DecidedAt = now,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Problem(StatusCodes.Status409Conflict, "db_access_already_decided", "You already decided this request.");
        }

        string action;
        if (decision == DbAccessApproval.DecisionReject)
        {
            var closed = await db.DbAccessGrants.Where(item => item.Id == id && item.Status == DbAccessGrant.StatusPending)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, DbAccessGrant.StatusRejected)
                    .SetProperty(item => item.ClosedBy, approver.Id)
                    .SetProperty(item => item.ClosedByEmail, approver.Email)
                    .SetProperty(item => item.ClosedAt, now)
                    .SetProperty(item => item.CloseReason, comment ?? "Rejected."), ct);
            if (closed != 1)
                return Problem(StatusCodes.Status409Conflict, "db_access_not_pending", "The request is no longer pending.");
            action = "DB_ACCESS_GRANT_REJECT";
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDbAccessGrant(grant.Level, "rejected");
        }
        else
        {
            var approvals = await db.DbAccessApprovals.CountAsync(item => item.GrantId == id && item.Decision == DbAccessApproval.DecisionApprove, ct);
            action = "DB_ACCESS_GRANT_APPROVE";
            if (approvals >= grant.RequiredApprovals)
            {
                var expires = now.AddMinutes(grant.DurationMinutes);
                // Atomic: two approvers finishing at once activate the grant once.
                var activated = await db.DbAccessGrants.Where(item => item.Id == id && item.Status == DbAccessGrant.StatusPending)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(item => item.Status, DbAccessGrant.StatusActive)
                        .SetProperty(item => item.ActivatedAt, now)
                        .SetProperty(item => item.ExpiresAt, expires), ct);
                if (activated == 1)
                {
                    action = "DB_ACCESS_GRANT_ACTIVATE";
                    His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDbAccessGrant(grant.Level, "approved");
                    if (grant.BreakGlass)
                        LogBreakGlass(loggers, "activated", grant, approver.Email);
                    if (grant.Level == DbAccessPolicy.LevelReadUnmasked && grant.DataClass == DbAccessPolicy.ClassSecret)
                        DbAccessRiskEvents.Write(loggers, "unmasked_secret_grant", grant, approver.Email);
                }
            }
        }
        var after = await db.DbAccessGrants.AsNoTracking().FirstAsync(item => item.Id == id, ct);
        await AdminAudit.LogAuthorizationChangeAsync(db, http, action, GrantResourceType, id.ToString("D"),
            comment ?? (decision == DbAccessApproval.DecisionReject ? "Database access request rejected." : "Database access request approved."),
            before, Snapshot(after), ct);
        var decisions = (await ApprovalsByGrantAsync(db, [id], ct)).GetValueOrDefault(id) ?? [];
        return Results.Ok(ToDto(after, decisions, approver.Id, false, now));
    }

    public static async Task<IResult> RevokeGrant(
        Guid id, RevokeRequest? request, HttpContext http, IdentityDbContext db, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (await ResolveActorAsync(http, db, ct) is not { } actor)
            return Results.Forbid();
        var grant = await db.DbAccessGrants.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (grant is null)
            return Problem(StatusCodes.Status404NotFound, "db_access_grant_not_found", "The grant does not exist.");
        var own = grant.RequestedBy == actor.Id;
        if (!own && !IsSuperAdmin(http.User) && !await IsInGroupAsync(db, actor.Id, grant.ApproverGroupKey, ct))
            return Problem(StatusCodes.Status403Forbidden, "db_access_revoke_forbidden", "Only the requester, an approver or a super admin can revoke this grant.");
        var reason = Blank(request?.Reason);
        if (reason is { Length: > 500 })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["At most 500 characters."] });
        var now = clock.GetUtcNow().UtcDateTime;
        var before = Snapshot(grant);
        var status = grant.Status == DbAccessGrant.StatusPending && own ? DbAccessGrant.StatusCancelled : DbAccessGrant.StatusRevoked;
        var closed = await db.DbAccessGrants
            .Where(item => item.Id == id && (item.Status == DbAccessGrant.StatusPending || item.Status == DbAccessGrant.StatusActive))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.ClosedBy, actor.Id)
                .SetProperty(item => item.ClosedByEmail, actor.Email)
                .SetProperty(item => item.ClosedAt, now)
                .SetProperty(item => item.CloseReason, reason ?? (own ? "Closed by the requester." : "Revoked.")), ct);
        if (closed != 1)
            return Problem(StatusCodes.Status409Conflict, "db_access_grant_closed", "Only pending or active grants can be revoked.");
        var after = await db.DbAccessGrants.AsNoTracking().FirstAsync(item => item.Id == id, ct);
        // The gateway sees "revoked" within 60 s (or before the next write) and closes the session and lease.
        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDbAccessGrant(grant.Level, status == DbAccessGrant.StatusCancelled ? "cancelled" : "revoked");
        await AdminAudit.LogAuthorizationChangeAsync(db, http, status == DbAccessGrant.StatusCancelled ? "DB_ACCESS_GRANT_CANCEL" : "DB_ACCESS_GRANT_REVOKE",
            GrantResourceType, id.ToString("D"), after.CloseReason ?? "Revoked.", before, Snapshot(after), ct);
        var decisions = (await ApprovalsByGrantAsync(db, [id], ct)).GetValueOrDefault(id) ?? [];
        return Results.Ok(ToDto(after, decisions, actor.Id, false, now));
    }

    // ── Column classification ───────────────────────────────────────────────

    public static async Task<IResult> ListClassification(string? db, HttpContext http, IdentityDbContext context, CancellationToken ct)
    {
        var query = context.DbColumnClassifications.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(db))
            query = query.Where(item => item.Db == db);
        var rows = await query.OrderBy(item => item.Db).ThenBy(item => item.SchemaName).ThenBy(item => item.TableName)
            .ThenBy(item => item.ColumnName).Take(2000).ToListAsync(ct);
        return Results.Ok(rows.Select(item => new ClassificationDto(item.Id, item.Db, item.SchemaName, item.TableName, item.ColumnName,
            item.Label, item.Mask, Utc(item.ChangedAt), item.ChangedByEmail)).ToArray());
    }

    public static async Task<IResult> ListClassificationChanges(HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        var me = CurrentUserId(http.User);
        var rows = await db.DbColumnClassificationChanges.AsNoTracking().OrderByDescending(item => item.RequestedAt)
            .Take(ListLimit).ToListAsync(ct);
        return Results.Ok(rows.Select(item => ToDto(item, me)).ToArray());
    }

    public static async Task<IResult> ProposeClassificationChange(
        ClassificationChangeRequest request, HttpContext http, IdentityDbContext db, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (StepUpAuthenticationGuard.RequireFreshMfa(http) is { } stepUp)
            return stepUp;
        if (await ResolveActorAsync(http, db, ct) is not { } actor)
            return Results.Forbid();
        if (!await CanGovernClassificationAsync(http, db, actor.Id, options.CurrentValue, ct))
            return Problem(StatusCodes.Status403Forbidden, "db_access_approver_required", "Only approvers and super admins can change column classification.");
        var errors = new Dictionary<string, string[]>();
        var action = request.Action?.Trim() ?? DbColumnClassificationChange.ActionUpsert;
        if (action is not (DbColumnClassificationChange.ActionUpsert or DbColumnClassificationChange.ActionDelete))
            errors["action"] = ["Use upsert or delete."];
        if (!DbAccessPolicy.IsValidDbName(request.Db?.Trim())) errors["db"] = ["A valid database name is required."];
        if (!DbAccessPolicy.IsValidIdentifier(request.Schema?.Trim())) errors["schema"] = ["A valid schema name is required."];
        if (!DbAccessPolicy.IsValidIdentifier(request.Table?.Trim())) errors["table"] = ["A valid table name is required."];
        if (!DbAccessPolicy.IsValidIdentifier(request.Column?.Trim())) errors["column"] = ["A valid column name is required."];
        if (action == DbColumnClassificationChange.ActionUpsert)
        {
            if (request.Label is null || !DbAccessPolicy.ColumnLabels.Contains(request.Label)) errors["label"] = ["Use sensitive or secret."];
            if (request.Mask is null || !DbAccessPolicy.Masks.Contains(request.Mask)) errors["mask"] = ["Use full, partial, hash or null."];
        }
        var reason = request.Reason?.Trim() ?? string.Empty;
        if (reason.Length < 10 || reason.Length > 500) errors["reason"] = ["Give a reason of 10-500 characters."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var change = new DbColumnClassificationChange
        {
            Id = Guid.NewGuid(), Action = action, Db = request.Db!.Trim(), SchemaName = request.Schema!.Trim(),
            TableName = request.Table!.Trim(), ColumnName = request.Column!.Trim(),
            Label = action == DbColumnClassificationChange.ActionUpsert ? request.Label : null,
            Mask = action == DbColumnClassificationChange.ActionUpsert ? request.Mask : null,
            Reason = reason, RequestedBy = actor.Id, RequestedByEmail = actor.Email, RequestedAt = clock.GetUtcNow().UtcDateTime,
        };
        db.DbColumnClassificationChanges.Add(change);
        await db.SaveChangesAsync(ct);
        await AdminAudit.LogAuthorizationChangeAsync(db, http, "DB_COLUMN_CLASSIFICATION_PROPOSE", ClassificationResourceType,
            change.Id.ToString("D"), reason, null, JsonSerializer.Serialize(change), ct);
        return Results.Created($"{IdentityApiRoutes.Admin}/db-access/column-classification/changes/{change.Id:D}", ToDto(change, actor.Id));
    }

    public static async Task<IResult> DecideClassificationChangeAsync(
        Guid id, bool approve, HttpContext http, IdentityDbContext db, IOptionsMonitor<DbAccessOptions> options,
        TimeProvider clock, CancellationToken ct)
    {
        if (StepUpAuthenticationGuard.RequireFreshMfa(http) is { } stepUp)
            return stepUp;
        if (await ResolveActorAsync(http, db, ct) is not { } actor)
            return Results.Forbid();
        if (!await CanGovernClassificationAsync(http, db, actor.Id, options.CurrentValue, ct))
            return Problem(StatusCodes.Status403Forbidden, "db_access_approver_required", "Only approvers and super admins can change column classification.");
        var change = await db.DbColumnClassificationChanges.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (change is null)
            return Problem(StatusCodes.Status404NotFound, "db_column_change_not_found", "The change does not exist.");
        if (change.RequestedBy == actor.Id)
            return Problem(StatusCodes.Status403Forbidden, "db_access_self_approval", "Another admin must decide this change.");
        if (change.Status != DbColumnClassificationChange.StatusPending)
            return Problem(StatusCodes.Status409Conflict, "db_column_change_closed", "The change was already decided.");
        var now = clock.GetUtcNow().UtcDateTime;
        var claimed = await db.DbColumnClassificationChanges
            .Where(item => item.Id == id && item.Status == DbColumnClassificationChange.StatusPending)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, approve ? DbColumnClassificationChange.StatusApplied : DbColumnClassificationChange.StatusRejected)
                .SetProperty(item => item.DecidedBy, actor.Id)
                .SetProperty(item => item.DecidedByEmail, actor.Email)
                .SetProperty(item => item.DecidedAt, now), ct);
        if (claimed != 1)
            return Problem(StatusCodes.Status409Conflict, "db_column_change_closed", "The change was already decided.");

        string? before = null, after = null;
        if (approve)
        {
            var existing = await db.DbColumnClassifications.FirstOrDefaultAsync(item => item.Db == change.Db &&
                item.SchemaName == change.SchemaName && item.TableName == change.TableName && item.ColumnName == change.ColumnName, ct);
            before = existing is null ? null : JsonSerializer.Serialize(existing);
            if (change.Action == DbColumnClassificationChange.ActionDelete)
            {
                if (existing is not null) db.DbColumnClassifications.Remove(existing);
            }
            else
            {
                existing ??= db.DbColumnClassifications.Add(new DbColumnClassification
                {
                    Id = Guid.NewGuid(), Db = change.Db, SchemaName = change.SchemaName, TableName = change.TableName,
                    ColumnName = change.ColumnName,
                }).Entity;
                existing.Label = change.Label!;
                existing.Mask = change.Mask!;
                existing.ChangedAt = now;
                existing.ChangedByEmail = $"{change.RequestedByEmail} (approved by {actor.Email})".Length > 256
                    ? actor.Email : $"{change.RequestedByEmail} (approved by {actor.Email})";
                after = JsonSerializer.Serialize(existing);
            }
            await db.SaveChangesAsync(ct);
        }
        await AdminAudit.LogAuthorizationChangeAsync(db, http,
            approve ? "DB_COLUMN_CLASSIFICATION_APPLY" : "DB_COLUMN_CLASSIFICATION_REJECT", ClassificationResourceType,
            id.ToString("D"), change.Reason, before, after, ct);
        var stored = await db.DbColumnClassificationChanges.AsNoTracking().FirstAsync(item => item.Id == id, ct);
        return Results.Ok(ToDto(stored, actor.Id));
    }

    private static async Task<bool> CanGovernClassificationAsync(
        HttpContext http, IdentityDbContext db, Guid userId, DbAccessOptions settings, CancellationToken ct) =>
        IsSuperAdmin(http.User) || IsApproverOfAny(await GroupKeysAsync(db, userId, ct), settings);

    // ── Audit view ──────────────────────────────────────────────────────────

    public static async Task<IResult> ListAudit(
        string? db, Guid? grantId, string? userId, string? outcome, int? take, bool? mine, HttpContext http, IdentityDbContext context,
        IOptionsMonitor<DbAccessOptions> options, CancellationToken ct)
    {
        if (CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var everyone = IsSuperAdmin(http.User) || IsApproverOfAny(await GroupKeysAsync(context, me, ct), options.CurrentValue);
        var query = context.DbAccessAuditRecords.AsNoTracking();
        // Non-approvers only see their own statements; "mine" is the console's history for anyone.
        if (!everyone || mine == true)
            query = query.Where(item => item.UserId == me.ToString("D"));
        else if (!string.IsNullOrWhiteSpace(userId))
            query = query.Where(item => item.UserId == userId);
        if (!string.IsNullOrWhiteSpace(db))
            query = query.Where(item => item.Db == db);
        if (grantId is { } grant)
            query = query.Where(item => item.GrantId == grant);
        if (!string.IsNullOrWhiteSpace(outcome))
            query = query.Where(item => item.Outcome == outcome);
        var rows = await query.OrderByDescending(item => item.Time).Take(Math.Clamp(take ?? 200, 1, 1000)).ToListAsync(ct);
        return Results.Ok(rows.Select(item => new AuditDto(item.Id, Utc(item.Time), item.GrantIdRaw, item.UserId, item.Email, item.Db,
            item.Level, item.Source, item.SourceReason, item.StatementFingerprint, item.StatementNormalized, item.StatementSha256,
            item.RowsReturned, item.RowsAffected, item.DurationMs, item.Outcome, item.BlockReason, item.Masked, item.ExportSha256,
            item.TenantKey)).ToArray());
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    internal sealed record Actor(Guid Id, string Email);

    /// <summary>Closes pending requests nobody decided in time and grants past their end.</summary>
    internal static async Task ExpireStaleAsync(IdentityDbContext db, DateTime now, CancellationToken ct)
    {
        // Bulk updates carry no level per row; the expiry count uses level "any".
        var expiredPending = await db.DbAccessGrants.Where(item => item.Status == DbAccessGrant.StatusPending && item.PendingUntil <= now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, DbAccessGrant.StatusExpired)
                .SetProperty(item => item.ClosedAt, now)
                .SetProperty(item => item.CloseReason, "Not approved in time."), ct);
        var expiredActive = await db.DbAccessGrants.Where(item => item.Status == DbAccessGrant.StatusActive && item.ExpiresAt <= now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, DbAccessGrant.StatusExpired)
                .SetProperty(item => item.ClosedAt, now)
                .SetProperty(item => item.CloseReason, "Grant time ended."), ct);
        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDbAccessGrant("any", "expired", expiredPending + expiredActive);
    }

    private static void Activate(DbAccessGrant grant, DateTime now)
    {
        grant.Status = DbAccessGrant.StatusActive;
        grant.ActivatedAt = now;
        grant.ExpiresAt = now.AddMinutes(grant.DurationMinutes);
    }

    /// <summary>Break-glass requests and activations; a Loki alert rule routes this event to Discord.</summary>
    private static void LogBreakGlass(ILoggerFactory loggers, string stage, DbAccessGrant grant, string actorEmail) =>
        loggers.CreateLogger("DbAccess.BreakGlass").LogWarning(
            "db_access_break_glass {Stage} grant {GrantId} db {Db} ({DataClass}) level {Level} tenant {Tenant} requester {Requester} actor {Actor} ticket {Ticket}",
            stage, grant.Id, grant.DbName, grant.DataClass, grant.Level, grant.TenantKey ?? (grant.CrossTenant ? "cross-tenant" : "-"),
            grant.RequestedByEmail, actorEmail, grant.TicketRef);

    internal static Guid? CurrentUserId(ClaimsPrincipal user)
    {
        var value = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue(HisHopeProtocolConstants.Claims.Subject);
        return Guid.TryParse(value, out var id) ? id : null;
    }

    internal static bool IsSuperAdmin(ClaimsPrincipal user) =>
        string.Equals(user.FindFirst(HisHopeProtocolConstants.Claims.SuperAdmin)?.Value, "true", StringComparison.OrdinalIgnoreCase);

    internal static bool HasFreshPasskey(ClaimsPrincipal user) =>
        AssuranceClaimResolver.ResolveFactors(user).Contains("passkey") &&
        AssuranceClaimResolver.HasFreshAuthentication(user, DbAccessPolicy.FreshMfaMinutes);

    private static bool IsApproverOfAny(IReadOnlySet<string> groups, DbAccessOptions settings) =>
        groups.Any(key => key == settings.ApproverGroupKey || key.StartsWith(DbAccessPolicy.ApproverGroupPrefix, StringComparison.Ordinal));

    internal static async Task<IReadOnlySet<string>> GroupKeysAsync(IdentityDbContext db, Guid userId, CancellationToken ct) =>
        (await (from membership in db.IamGroupMemberships.AsNoTracking()
                join grp in db.IamGroups.AsNoTracking() on membership.GroupId equals grp.Id
                where membership.UserId == userId && grp.IsActive && grp.Key.StartsWith("openship-db-")
                select grp.Key).Distinct().ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Active tenant scopes the caller may act for, by <see cref="IamTenantScopeResolver"/> (the resolution the
    /// IAM endpoints use): none when it denies, every active tenant when it is unrestricted.
    /// </summary>
    internal static async Task<IReadOnlyList<TenantOptionDto>> ActableTenantsAsync(
        IdentityDbContext db, ClaimsPrincipal user, IConglomerateTenantRegistry? registry, CancellationToken ct)
    {
        var filter = await IamTenantScopeResolver.ResolveAsync(db, user, requestedScopeId: null, registry, ct);
        if (filter.AccessDenied)
            return [];
        var tenants = await db.IamScopes.AsNoTracking()
            .Where(scope => scope.IsActive && scope.Kind == "tenant")
            .OrderBy(scope => scope.DisplayName)
            .Select(scope => new TenantOptionDto(scope.Key, scope.DisplayName))
            .ToListAsync(ct);
        if (filter.AllowedTenantKeys is { } allowed)
        {
            var keys = allowed.ToHashSet(StringComparer.OrdinalIgnoreCase);
            tenants = tenants.Where(item => keys.Contains(item.Key)).ToList();
        }
        return tenants.Where(item => DbAccessPolicy.IsValidTenantKey(item.Key)).ToArray();
    }

    internal static Task<bool> IsInGroupAsync(IdentityDbContext db, Guid userId, string groupKey, CancellationToken ct) =>
        (from membership in db.IamGroupMemberships.AsNoTracking()
         join grp in db.IamGroups.AsNoTracking() on membership.GroupId equals grp.Id
         where membership.UserId == userId && grp.IsActive && grp.Key == groupKey
         select membership.Id).AnyAsync(ct);

    internal static async Task<Actor?> ResolveActorAsync(HttpContext http, IdentityDbContext db, CancellationToken ct)
    {
        if (CurrentUserId(http.User) is not { } id) return null;
        var stored = await db.Users.AsNoTracking().Where(user => user.Id == id && user.IsActive)
            .Select(user => new { user.Email, user.UserName }).FirstOrDefaultAsync(ct);
        if (stored is null) return null;
        var email = stored.Email ?? stored.UserName ?? id.ToString("D");
        return new Actor(id, email.Length > 256 ? email[..256] : email);
    }

    private static async Task<Dictionary<Guid, List<DbAccessApproval>>> ApprovalsByGrantAsync(
        IdentityDbContext db, Guid[] ids, CancellationToken ct) =>
        ids.Length == 0
            ? []
            : (await db.DbAccessApprovals.AsNoTracking().Where(item => ids.Contains(item.GrantId)).OrderBy(item => item.DecidedAt).ToListAsync(ct))
                .GroupBy(item => item.GrantId).ToDictionary(group => group.Key, group => group.ToList());

    internal static GrantDto ToDto(DbAccessGrant item, IReadOnlyList<DbAccessApproval> approvals, Guid? me, bool canDecide, DateTime now)
    {
        var status = item.Status == DbAccessGrant.StatusActive && item.ExpiresAt <= now ? DbAccessGrant.StatusExpired
            : item.Status == DbAccessGrant.StatusPending && item.PendingUntil <= now ? DbAccessGrant.StatusExpired
            : item.Status;
        var remaining = status == DbAccessGrant.StatusActive && item.ExpiresAt is { } end ? (int)Math.Ceiling((end - now).TotalMinutes) : 0;
        return new GrantDto(item.Id, item.DatabaseId, item.DbName, item.DataClass, item.Level, item.Export, item.Reason, item.TicketRef,
            item.DurationMinutes, item.RequiredApprovals, item.RequiresPasskey, item.BreakGlass, item.ApproverGroupKey, status,
            item.RequestedBy, item.RequestedByEmail, Utc(item.RequestedAt), Utc(item.PendingUntil), UtcOrNull(item.ActivatedAt),
            UtcOrNull(item.ExpiresAt), item.ClosedByEmail, UtcOrNull(item.ClosedAt), item.CloseReason,
            approvals.Select(approval => new ApprovalDto(approval.ApproverEmail, approval.Decision, approval.Comment, approval.WithPasskey,
                Utc(approval.DecidedAt))).ToArray(),
            item.RequestedBy == me, canDecide, Math.Max(remaining, 0), item.TenantKey, item.CrossTenant);
    }

    private static ClassificationChangeDto ToDto(DbColumnClassificationChange item, Guid? me) => new(
        item.Id, item.Action, item.Db, item.SchemaName, item.TableName, item.ColumnName, item.Label, item.Mask, item.Reason,
        item.Status, item.RequestedByEmail, Utc(item.RequestedAt), item.DecidedByEmail, UtcOrNull(item.DecidedAt), item.RequestedBy == me);

    private static string Snapshot(DbAccessGrant grant) => JsonSerializer.Serialize(new
    {
        grant.Id, grant.DbName, grant.DataClass, grant.Level, grant.TenantKey, grant.CrossTenant, grant.Export, grant.TicketRef, grant.DurationMinutes,
        grant.RequiredApprovals, grant.RequiresPasskey, grant.BreakGlass, grant.ApproverGroupKey, grant.Status,
        grant.RequestedByEmail, grant.ActivatedAt, grant.ExpiresAt, grant.ClosedByEmail, grant.CloseReason,
    });

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime? UtcOrNull(DateTime? value) => value is { } v ? Utc(v) : null;
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static IResult Problem(int status, string code, string detail) =>
        Results.Problem(statusCode: status, detail: detail, extensions: new Dictionary<string, object?> { ["errorCode"] = code });

    private static IResult Disabled() =>
        Problem(StatusCodes.Status404NotFound, "db_access_disabled", "Database access is disabled.");

    internal static IResult PasskeyRequired() =>
        Problem(StatusCodes.Status403Forbidden, "passkey_step_up_required",
            "This database needs a passkey sign-in within the last 15 minutes.");
}
