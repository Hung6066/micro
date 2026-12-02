using System.Security.Claims;
using System.Text.Json;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.DbAccess;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Application.Conglomerate;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Testing;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Tenant-scoped Database Access grants (micro ADR 019 section 7, openship db-access-design.md section 20):
/// a grant may name one tenant the requester can act for; without one, a grant on a tenant-RLS database
/// is cross-tenant break-glass (two approvers, ticket, at most 60 minutes); the tenant reaches the
/// gateway in the grant status, the session token (<c>tenant_key</c>) and the audit record.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class DbAccessTenantScopeTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Tenant_scoped_grant_is_stored_and_reaches_the_gateway_status_and_the_session_token()
    {
        var (tenantA, _) = await AddTenantsAsync();
        var database = await AddDatabaseAsync("internal", tenantRls: true);
        var user = await CreateUserAsync("tenant-reader");
        await AddMemberAsync(DbAccessPolicy.ReaderGroup, user.Id);

        var result = await CreateGrantAsync(user, [tenantA], new DbAccessEndpoints.CreateGrantRequest(
            database.Id, "read", 30, "Check one tenant's orders", null, false, tenantA.ToUpperInvariant()));
        var created = Assert.IsType<Created<DbAccessEndpoints.GrantDto>>(result).Value!;
        // Tenant-scoped read for a reader stays self-service; the key is stored in its canonical spelling.
        Assert.Equal("active", created.Status);
        Assert.Equal(tenantA, created.TenantKey);
        Assert.False(created.CrossTenant);
        Assert.False(created.BreakGlass);
        Assert.Equal(0, created.RequiredApprovals);

        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var stored = await db.DbAccessGrants.AsNoTracking().SingleAsync(item => item.Id == created.Id);
        Assert.Equal(tenantA, stored.TenantKey);

        var status = Assert.IsType<Ok<DbAccessGatewayEndpoints.GrantStatusResponse>>(await DbAccessGatewayEndpoints.GetGrant(
            created.Id.ToString("D"), db, scope.ServiceProvider.GetRequiredService<TimeProvider>(), CancellationToken.None)).Value!;
        Assert.Equal(tenantA, status.TenantKey);
        Assert.Contains($"\"tenantKey\":\"{tenantA}\"", JsonSerializer.Serialize(status));

        var issued = await scope.ServiceProvider.GetRequiredService<DbAccessSessionTokenIssuer>()
            .IssueAsync(HumanContext(scope, user, [tenantA]).User, stored, user.Email, CancellationToken.None);
        var jwt = new JsonWebToken(Assert.IsType<DbAccessSessionTokenIssuer.IssuedToken>(issued).Token);
        Assert.Equal(tenantA, jwt.GetClaim("tenant_key").Value);
        Assert.Equal("read", jwt.GetClaim("level").Value);
    }

    [Fact]
    public async Task Grant_without_tenant_on_a_tenant_rls_database_is_cross_tenant_break_glass_with_four_eyes()
    {
        var (tenantA, _) = await AddTenantsAsync();
        var database = await AddDatabaseAsync("internal", tenantRls: true);
        var user = await CreateUserAsync("cross-reader");
        await AddMemberAsync(DbAccessPolicy.ReaderGroup, user.Id);

        var noTicket = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(database.Id, "read", 30, "Compare all tenants' counts", null, false));
        Assert.Contains("ticketRef", ValidationErrors(noTicket));
        var tooLong = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(database.Id, "read", 90, "Compare all tenants' counts", "INC-42", false));
        Assert.Contains("durationMinutes", ValidationErrors(tooLong));

        var result = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(database.Id, "read", 60, "Compare all tenants' counts", "INC-42", false));
        var grant = Assert.IsType<Created<DbAccessEndpoints.GrantDto>>(result).Value!;
        Assert.Equal("pending", grant.Status);
        Assert.True(grant.CrossTenant);
        Assert.Null(grant.TenantKey);
        Assert.True(grant.BreakGlass);
        Assert.Equal(2, grant.RequiredApprovals);

        var first = await CreateUserAsync("cross-approver-a");
        var second = await CreateUserAsync("cross-approver-b");
        await AddMemberAsync(DbAccessPolicy.DefaultApproverGroup, first.Id);
        await AddMemberAsync(DbAccessPolicy.DefaultApproverGroup, second.Id);
        Assert.Null(await DecideAsync(grant.Id, first));
        Assert.Equal("pending", await StoredStatusAsync(grant.Id));
        Assert.Null(await DecideAsync(grant.Id, second));
        Assert.Equal("active", await StoredStatusAsync(grant.Id));

        // A cross-tenant grant has no tenant claim: the gateway sets nothing.
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var stored = await db.DbAccessGrants.AsNoTracking().SingleAsync(item => item.Id == grant.Id);
        Assert.True(stored.CrossTenant);
        var issued = await scope.ServiceProvider.GetRequiredService<DbAccessSessionTokenIssuer>()
            .IssueAsync(HumanContext(scope, user, [tenantA]).User, stored, user.Email, CancellationToken.None);
        Assert.False(new JsonWebToken(issued!.Token).TryGetClaim("tenant_key", out _));
        Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
            item.Action == "AUTHZ_DB_ACCESS_GRANT_ACTIVATE" && item.ResourceId == grant.Id.ToString("D")));
    }

    [Fact]
    public async Task Tenant_is_refused_on_a_database_without_tenant_rls_on_ddl_and_for_a_tenant_the_user_cannot_act_for()
    {
        var (tenantA, tenantB) = await AddTenantsAsync();
        var plain = await AddDatabaseAsync("internal", tenantRls: false);
        var scoped = await AddDatabaseAsync("internal", tenantRls: true);
        var user = await CreateUserAsync("tenant-outsider");

        var notScoped = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(plain.Id, "read", 30, "Look at one tenant only", null, false, tenantA));
        Assert.Contains("tenantKey", ValidationErrors(notScoped));

        var ddl = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(scoped.Id, "ddl", 30, "Add an index for one tenant", "INC-7", false, tenantA));
        Assert.Contains("tenantKey", ValidationErrors(ddl));

        var malformed = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(scoped.Id, "read", 30, "Look at one tenant only", null, false, "a b"));
        Assert.Contains("tenantKey", ValidationErrors(malformed));

        var other = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(scoped.Id, "read", 30, "Look at one tenant only", null, false, tenantB));
        Assert.Equal("db_access_tenant_not_allowed", ErrorCode(other));

        var unknown = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(scoped.Id, "read", 30, "Look at one tenant only", null, false, "no-such-tenant"));
        Assert.Equal("db_access_tenant_not_allowed", ErrorCode(unknown));

        // A member of no tenant at all is denied by the resolver.
        var none = await CreateGrantAsync(user, [],
            new DbAccessEndpoints.CreateGrantRequest(scoped.Id, "read", 30, "Look at one tenant only", null, false, tenantA));
        Assert.Equal("db_access_tenant_not_allowed", ErrorCode(none));

        // An inactive tenant scope cannot be chosen even by a member.
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.IamScopes.Where(item => item.Key == tenantB).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.IsActive, false));
        }
        var inactive = await CreateGrantAsync(user, [tenantB],
            new DbAccessEndpoints.CreateGrantRequest(scoped.Id, "read", 30, "Look at one tenant only", null, false, tenantB));
        Assert.Equal("db_access_tenant_not_allowed", ErrorCode(inactive));

        var ok = await CreateGrantAsync(user, [tenantA],
            new DbAccessEndpoints.CreateGrantRequest(scoped.Id, "read", 30, "Look at one tenant only", null, false, tenantA));
        var pending = Assert.IsType<Created<DbAccessEndpoints.GrantDto>>(ok).Value!;
        Assert.Equal(tenantA, pending.TenantKey);
        Assert.Equal(1, pending.RequiredApprovals); // not a reader: the section 4 matrix, unchanged
    }

    [Fact]
    public async Task Catalog_lists_tenant_rls_cross_tenant_policies_and_the_tenants_the_user_may_act_for()
    {
        var (tenantA, tenantB) = await AddTenantsAsync();
        var scoped = await AddDatabaseAsync("internal", tenantRls: true);
        var plain = await AddDatabaseAsync("internal", tenantRls: false);
        var user = await CreateUserAsync("catalog-viewer");

        await using var scope = fixture.Services.CreateAsyncScope();
        var catalog = Assert.IsType<Ok<DbAccessEndpoints.CatalogResponse>>(await DbAccessEndpoints.GetCatalog(
            HumanContext(scope, user, [tenantA]), scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>(),
            scope.ServiceProvider.GetRequiredService<IConglomerateTenantRegistry>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(), CancellationToken.None)).Value!;

        var scopedDto = catalog.Databases.Single(item => item.Id == scoped.Id);
        Assert.True(scopedDto.TenantRls);
        var crossRead = scopedDto.CrossTenantPolicies!.Single(item => item.Level == "read");
        Assert.True(crossRead is { BreakGlass: true, RequiresTicket: true, RequiredApprovals: 2, SelfService: false });
        Assert.Equal(DbAccessPolicy.CrossTenantMaxMinutes, crossRead.MaxMinutes);
        var plainDto = catalog.Databases.Single(item => item.Id == plain.Id);
        Assert.False(plainDto.TenantRls);
        Assert.Null(plainDto.CrossTenantPolicies);

        Assert.Contains(catalog.Tenants!, item => item.Key == tenantA);
        Assert.DoesNotContain(catalog.Tenants!, item => item.Key == tenantB);
    }

    [Fact]
    public async Task Super_admin_flags_a_database_as_tenant_rls_and_other_updates_keep_the_flag()
    {
        var database = await AddDatabaseAsync("internal", tenantRls: false);
        var admin = await CreateUserAsync("catalog-admin");
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var http = HumanContext(scope, admin, [], superAdmin: true);

        var on = await DbAccessEndpoints.UpdateDatabase(database.Id,
            new DbAccessEndpoints.DatabaseRequest(null, "Tenant db", null, "internal", null, true, TenantRls: true), http, db, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(on).StatusCode);
        Assert.True((await db.DbAccessDatabases.AsNoTracking().SingleAsync(item => item.Id == database.Id)).TenantRls);

        // A client that does not send the flag (older admin-app) leaves it unchanged.
        await DbAccessEndpoints.UpdateDatabase(database.Id,
            new DbAccessEndpoints.DatabaseRequest(null, "Tenant db 2", null, "internal", null, true), http, db, clock, CancellationToken.None);
        Assert.True((await db.DbAccessDatabases.AsNoTracking().SingleAsync(item => item.Id == database.Id)).TenantRls);

        var notAdmin = await DbAccessEndpoints.UpdateDatabase(database.Id,
            new DbAccessEndpoints.DatabaseRequest(null, "Tenant db", null, "internal", null, true, TenantRls: false),
            HumanContext(scope, admin, []), db, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeHttpResult>(notAdmin).StatusCode);
        Assert.True((await db.DbAccessDatabases.AsNoTracking().SingleAsync(item => item.Id == database.Id)).TenantRls);
    }

    [Fact]
    public async Task Audit_post_stores_tenant_key_and_rejects_a_malformed_one()
    {
        var grantId = Guid.NewGuid();
        var record = new DbAccessGatewayEndpoints.AuditRecordRequest(DateTimeOffset.UtcNow, grantId.ToString("D"),
            IdentityTestData.AdminId.ToString("D"), "admin@hishop.com", "osdb_app", "read", "replica", null, "a1b2c3",
            "SELECT id FROM orders WHERE id = $1", new string('b', 64), 1, 0, 3, "ok", null, true, null, "tenant-a");
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var ok = await DbAccessGatewayEndpoints.PostAudit(record, WorkloadContext(), db, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status204NoContent, Assert.IsAssignableFrom<IStatusCodeHttpResult>(ok).StatusCode);
        Assert.Equal("tenant-a", (await db.DbAccessAuditRecords.AsNoTracking().SingleAsync(item => item.GrantId == grantId)).TenantKey);

        var json = JsonSerializer.Deserialize<DbAccessGatewayEndpoints.AuditRecordRequest>(
            JsonSerializer.Serialize(record with { GrantId = Guid.NewGuid().ToString("D") }))!;
        Assert.Equal("tenant-a", json.TenantKey);
        Assert.Contains("\"tenant_key\":\"tenant-a\"", JsonSerializer.Serialize(record));

        var bad = await DbAccessGatewayEndpoints.PostAudit(record with { TenantKey = "x'; --" }, WorkloadContext(), db, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(bad).StatusCode);
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private sealed record TestUser(Guid Id, string Email);

    private async Task<(string A, string B)> AddTenantsAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var a = new IamScope { Key = $"dbt-a-{suffix}", DisplayName = $"Tenant A {suffix}", Kind = "tenant" };
        var b = new IamScope { Key = $"dbt-b-{suffix}", DisplayName = $"Tenant B {suffix}", Kind = "tenant" };
        db.IamScopes.AddRange(a, b);
        await db.SaveChangesAsync();
        return (a.Key, b.Key);
    }

    private async Task<TestUser> CreateUserAsync(string prefix)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var email = $"db-{prefix}-{Guid.NewGuid():N}@example.test";
        var user = new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Db", LastName = prefix };
        Assert.True((await userManager.CreateAsync(user, "DbAccess!12345")).Succeeded);
        return new TestUser(user.Id, email);
    }

    private async Task AddMemberAsync(string groupKey, Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var group = await db.IamGroups.FirstOrDefaultAsync(item => item.Key == groupKey);
        if (group is null)
        {
            var scopeId = await db.IamScopes.Select(item => (Guid?)item.Id).FirstOrDefaultAsync();
            if (scopeId is null)
            {
                var created = new IamScope { Key = $"db-access-test-{Guid.NewGuid():N}"[..30], DisplayName = "DB access tests", Kind = "tenant" };
                db.IamScopes.Add(created);
                scopeId = created.Id;
            }
            group = new IamGroup { Key = groupKey, DisplayName = groupKey, ScopeId = scopeId.Value };
            db.IamGroups.Add(group);
            await db.SaveChangesAsync();
        }
        if (!await db.IamGroupMemberships.AnyAsync(item => item.GroupId == group.Id && item.UserId == userId))
        {
            db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = userId });
            await db.SaveChangesAsync();
        }
    }

    private async Task<DbAccessDatabase> AddDatabaseAsync(string dataClass, bool tenantRls)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var item = new DbAccessDatabase
        {
            Id = Guid.NewGuid(), Name = $"itest_{Guid.NewGuid():N}"[..20], DisplayName = $"Tenant test {dataClass}", DataClass = dataClass,
            TenantRls = tenantRls, IsActive = true, AddedAt = DateTime.UtcNow, AddedByEmail = "tests@example.test",
        };
        db.DbAccessDatabases.Add(item);
        await db.SaveChangesAsync();
        return item;
    }

    private async Task<IResult> CreateGrantAsync(TestUser user, string[] tenants, DbAccessEndpoints.CreateGrantRequest request)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await DbAccessEndpoints.CreateGrant(request, HumanContext(scope, user, tenants),
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>(),
            scope.ServiceProvider.GetRequiredService<IConglomerateTenantRegistry>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>(), CancellationToken.None);
    }

    private async Task<string?> DecideAsync(Guid grantId, TestUser approver)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var result = await DbAccessEndpoints.DecideAsync(grantId, DbAccessApproval.DecisionApprove,
            new DbAccessEndpoints.DecisionRequest("ok"), HumanContext(scope, approver, []),
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<DbAccessOptions>>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>(), CancellationToken.None);
        return ErrorCode(result);
    }

    private async Task<string> StoredStatusAsync(Guid grantId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().DbAccessGrants.AsNoTracking()
            .SingleAsync(item => item.Id == grantId)).Status;
    }

    private static DefaultHttpContext HumanContext(AsyncServiceScope scope, TestUser user, string[] tenants, bool superAdmin = false)
    {
        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString("D")),
            new("email", user.Email),
            new("principal_type", "human"),
            new("auth_time", DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("amr", "pwd"),
            new("amr", "otp"),
        };
        claims.AddRange(tenants.Select(key => new Claim(IamTenantScopeResolver.TenantMembershipClaimType, key)));
        if (superAdmin)
            claims.Add(new Claim(HisHopeProtocolConstants.Claims.SuperAdmin, "true"));
        return new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")),
        };
    }

    private static DefaultHttpContext WorkloadContext() => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "openship-db-access-gateway"),
            new Claim("client_id", "openship-db-access-gateway"),
            new Claim("principal_type", "workload"),
            new Claim("scope", His.Hope.Contracts.Identity.IdentityApiRoutes.DbAccessGatewayScope),
        ], "test")),
    };

    private static ICollection<string> ValidationErrors(IResult result) =>
        Assert.IsType<HttpValidationProblemDetails>(Assert.IsType<ProblemHttpResult>(result).ProblemDetails).Errors.Keys;

    /// <summary>errorCode of a ProblemHttpResult, null for any 2xx result.</summary>
    private static string? ErrorCode(IResult result)
    {
        if (result is ProblemHttpResult problem)
            return problem.ProblemDetails.Extensions.TryGetValue("errorCode", out var code) ? code?.ToString() : problem.StatusCode.ToString();
        var status = Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode;
        return status is >= 200 and < 300 ? null : status?.ToString();
    }
}
