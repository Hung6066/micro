using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// ADR 019 phase P0 for IdentityService: tenant-restricted administrators only see and
/// create data inside their tenants; unrestricted (single-tenant / HQ) callers are unchanged.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class TenantFailClosedEndpointTests(IdentityServiceTestFixture fixture)
{
    private readonly string _rateLimitKey = $"tenant-p0-{Guid.NewGuid():N}";

    [Fact]
    public async Task Iam_overview_counts_only_audit_events_of_the_callers_tenants()
    {
        var tenant = await CreateTenantScopeAsync();
        var member = await CreateUserAsync(tenant.Key);
        var outsider = await CreateUserAsync(tenantKey: null);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.AuditLogs.AddRange(
                new AuditLog { UserId = member.ToString(), UserName = "member", Action = "READ", ResourceType = "User", Timestamp = DateTime.UtcNow },
                new AuditLog { UserId = outsider.ToString(), UserName = "outsider", Action = "READ", ResourceType = "User", Timestamp = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        var restricted = await SendAsync(HttpMethod.Get, $"{IdentityApiRoutes.AdminIam}/overview",
            await AdminTokenAsync(tenant.Key));
        Assert.Equal(HttpStatusCode.OK, restricted.StatusCode);
        var restrictedCount = (await restricted.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("auditEventsLast24Hours").GetInt32();
        Assert.Equal(1, restrictedCount);

        var unrestricted = await SendAsync(HttpMethod.Get, $"{IdentityApiRoutes.AdminIam}/overview",
            await fixture.CreateFreshMfaAdminTokenAsync());
        Assert.Equal(HttpStatusCode.OK, unrestricted.StatusCode);
        var unrestrictedCount = (await unrestricted.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("auditEventsLast24Hours").GetInt32();
        Assert.True(unrestrictedCount >= 2, $"unrestricted callers count every audit event (got {unrestrictedCount})");
    }

    [Fact]
    public async Task User_created_by_a_tenant_admin_gets_that_tenants_membership()
    {
        var tenant = await CreateTenantScopeAsync();

        var response = await SendAsync(HttpMethod.Post, IdentityApiRoutes.AdminUsers,
            await AdminTokenAsync(tenant.Key), await NewUserBodyAsync());

        await AssertStatusAsync(HttpStatusCode.Created, response);
        var userId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(new[] { tenant.Key }, await MembershipsAsync(userId));

        // The creating tenant admin can read the new account afterwards.
        var read = await SendAsync(HttpMethod.Get, $"{IdentityApiRoutes.AdminUsers}/{userId:D}", await AdminTokenAsync(tenant.Key));
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task Tenant_admin_of_several_tenants_must_select_the_target_tenant()
    {
        var first = await CreateTenantScopeAsync();
        var second = await CreateTenantScopeAsync();
        var token = await AdminTokenAsync(first.Key, second.Key);

        string rejectedName = "";
        var ambiguous = await SendAsync(HttpMethod.Post, IdentityApiRoutes.AdminUsers, token, await NewUserBodyAsync(name => rejectedName = name));
        Assert.Equal(HttpStatusCode.BadRequest, ambiguous.StatusCode);
        Assert.Equal(UserEndpoints.TenantRequiredErrorCode,
            (await ambiguous.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            Assert.False(await db.Users.AnyAsync(user => user.UserName == rejectedName), "a rejected create must not leave an account behind");
        }

        var scoped = await SendAsync(HttpMethod.Post, $"{IdentityApiRoutes.AdminUsers}?scopeId={second.Id:D}", token, await NewUserBodyAsync());
        await AssertStatusAsync(HttpStatusCode.Created, scoped);
        var userId = (await scoped.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(new[] { second.Key }, await MembershipsAsync(userId));
    }

    [Fact]
    public async Task Unrestricted_admin_creates_users_without_a_tenant_membership()
    {
        var response = await SendAsync(HttpMethod.Post, IdentityApiRoutes.AdminUsers,
            await fixture.CreateFreshMfaAdminTokenAsync(), await NewUserBodyAsync());

        await AssertStatusAsync(HttpStatusCode.Created, response);
        var userId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Empty(await MembershipsAsync(userId));
    }

    private static async Task AssertStatusAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        if (response.StatusCode != expected)
            Assert.Fail($"Expected {expected} but got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>
    /// Create-user body. The role is a permission-less test role: the handler otherwise assigns the
    /// default "Provider" role, which the integration database does not seed.
    /// </summary>
    private async Task<object> NewUserBodyAsync(Action<string>? onName = null)
    {
        const string roleName = "tenant-p0-member";
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
            if (!await roleManager.RoleExistsAsync(roleName))
                await roleManager.CreateAsync(new Role { Name = roleName, Description = "Tenant P0 integration test role" });
        }

        var userName = $"tenant-p0-{Guid.NewGuid():N}"[..24];
        onName?.Invoke(userName);
        return new
        {
            username = userName,
            email = $"{userName}@example.test",
            password = IdentityTestData.DefaultPassword,
            firstName = "Tenant",
            lastName = "Member",
            role = roleName,
        };
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var client = fixture.CreateSessionClient();
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-RateLimit-Key", _rateLimitKey);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.InnerClient.SendAsync(request);
    }

    private async Task<IamScope> CreateTenantScopeAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var key = $"tenant-p0-{Guid.NewGuid():N}"[..24];
        var tenant = new IamScope { Key = key, DisplayName = key, Kind = "tenant", IsActive = true };
        db.IamScopes.Add(tenant);
        await db.SaveChangesAsync();
        return tenant;
    }

    private async Task<Guid> CreateUserAsync(string? tenantKey)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var name = $"tenant-p0-{Guid.NewGuid():N}"[..24];
        var user = new User { UserName = name, Email = $"{name}@example.test", EmailConfirmed = true, IsActive = true };
        Assert.True((await userManager.CreateAsync(user, IdentityTestData.DefaultPassword)).Succeeded);
        if (tenantKey is not null)
            await userManager.AddClaimAsync(user, new Claim(IamTenantScopeResolver.TenantMembershipClaimType, tenantKey));
        return user.Id;
    }

    private async Task<string[]> MembershipsAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        return await db.UserClaims.AsNoTracking()
            .Where(claim => claim.UserId == userId && claim.ClaimType == IamTenantScopeResolver.TenantMembershipClaimType)
            .Select(claim => claim.ClaimValue!)
            .ToArrayAsync();
    }

    /// <summary>
    /// A fresh-MFA bearer token for the seeded administrator whose tenant claims are only the given
    /// tenants, i.e. a tenant-restricted (non-HQ) administrator.
    /// </summary>
    private async Task<string> AdminTokenAsync(params string[] memberships)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var tokenGenerator = scope.ServiceProvider.GetRequiredService<JwtTokenGenerator>();
        var user = (await userManager.FindByEmailAsync(IdentityTestData.AdminEmail))!;
        var roles = await userManager.GetRolesAsync(user);
        var roleIds = await db.Roles.Where(role => roles.Contains(role.Name!)).Select(role => role.Id).ToListAsync();
        var permissions = await db.RolePermissions.Where(link => roleIds.Contains(link.RoleId))
            .Select(link => link.PermissionCode).Distinct().ToListAsync();
        var additional = memberships
            .Select(membership => new Claim(IamTenantScopeResolver.TenantMembershipClaimType, membership))
            .Append(new Claim("tenant_id", memberships[0]))
            .Append(new Claim("portal_class", His.Hope.IdentityService.Application.Conglomerate.ConglomerateConstants.PortalClassOperator))
            .Append(new Claim("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return tokenGenerator.GenerateAccessToken(user, roles, permissions, ["pwd", "mfa"], additional).token;
    }
}
