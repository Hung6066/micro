using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Clean-up of access requests approved before time-bound access existed (micro d11d90ea):
/// those approvals gave the requested roles for good. Admins list them with the subject's
/// current roles and remove the requested roles that are still held.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class LegacyAccessApprovalCleanupTests(IdentityServiceTestFixture fixture)
{
    private static readonly string Legacy = $"{IdentityApiRoutes.AdminAccessRequests}/legacy-approvals";
    private static string RemoveRoles(Guid id) => $"{IdentityApiRoutes.AdminAccessRequest(id)}/remove-legacy-roles";

    [Fact]
    public async Task Legacy_approvals_are_listed_with_requested_and_current_roles_and_others_are_not()
    {
        var held = await CreateRoleAsync("legacy-held");
        var dropped = await CreateRoleAsync("legacy-dropped");
        var standing = await CreateRoleAsync("legacy-standing");
        var subject = await CreateSubjectAsync(held.Name!, standing.Name!);
        var approver = await CreateSubjectAsync();
        var legacyId = await SeedLegacyApprovalAsync(subject.Id, [held.Id, dropped.Id], approver.Id.ToString());
        var timeBoundId = await SeedTimeBoundApprovalAsync(subject.Id, [standing.Id], DateTime.UtcNow.AddHours(4));
        var cleanedId = await SeedLegacyApprovalAsync(subject.Id, [held.Id], approver.Id.ToString(), revokedAt: DateTime.UtcNow.AddDays(-1));

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var response = await session.GetWithCookiesAsync(Legacy);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.DoesNotContain(items, item => item.GetProperty("id").GetGuid() == timeBoundId);
        Assert.DoesNotContain(items, item => item.GetProperty("id").GetGuid() == cleanedId);
        var listed = items.Single(item => item.GetProperty("id").GetGuid() == legacyId);
        Assert.Equal(subject.Email, listed.GetProperty("subjectEmail").GetString());
        Assert.Equal(approver.Email, listed.GetProperty("approvedByEmail").GetString());
        Assert.Equal(new[] { held.Name!, standing.Name! }.OrderBy(name => name, StringComparer.OrdinalIgnoreCase),
            listed.GetProperty("currentRoles").EnumerateArray().Select(role => role.GetString()!));
        var requested = listed.GetProperty("requestedRoles").EnumerateArray()
            .ToDictionary(role => role.GetProperty("name").GetString()!, role => role.GetProperty("stillHeld").GetBoolean());
        Assert.True(requested[held.Name!]);
        Assert.False(requested[dropped.Name!]);
        Assert.Equal(JsonValueKind.String, listed.GetProperty("decidedAt").ValueKind);
    }

    [Fact]
    public async Task Legacy_endpoints_require_an_authenticated_admin()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.AnonymousClient.GetAsync(Legacy)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await fixture.AnonymousClient.PostAsJsonAsync(RemoveRoles(Guid.NewGuid()), new { })).StatusCode);
    }

    [Fact]
    public async Task Removing_legacy_roles_needs_fresh_mfa_takes_back_only_held_requested_roles_and_ends_sessions()
    {
        var held = await CreateRoleAsync("legacy-remove");
        var dropped = await CreateRoleAsync("legacy-gone");
        var standing = await CreateRoleAsync("legacy-keep");
        var subject = await CreateSubjectAsync(held.Name!, standing.Name!);
        var legacyId = await SeedLegacyApprovalAsync(subject.Id, [held.Id, dropped.Id], Guid.NewGuid().ToString());
        var stampBefore = await SecurityStampAsync(subject.Id);

        using (var passwordOnly = fixture.CreateSessionClient())
        {
            Assert.Equal(HttpStatusCode.OK,
                (await passwordOnly.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password)).StatusCode);
            var refused = await passwordOnly.PostWithCookiesAsync(RemoveRoles(legacyId), new { });
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("step_up_required", await ErrorCodeAsync(refused));
        }
        Assert.Contains(held.Name!, await RolesOfAsync(subject.Id));

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var removed = await session.PostWithCookiesAsync(RemoveRoles(legacyId), new { });

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var body = await removed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { held.Name! }, body.GetProperty("removedRoles").EnumerateArray().Select(role => role.GetString()!));
        Assert.Equal(new[] { standing.Name! }, await RolesOfAsync(subject.Id));
        var stored = await LoadRequestAsync(legacyId);
        Assert.NotNull(stored.AccessRevokedAt);
        Assert.Equal("approved", stored.Status);
        Assert.NotEqual(stampBefore, await SecurityStampAsync(subject.Id));
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
                item.Action == "AUTHZ_ACCESS_LEGACY_REMOVE" && item.ResourceId == legacyId.ToString()));
        }
        var listed = await (await session.GetWithCookiesAsync(Legacy)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(listed.EnumerateArray(), item => item.GetProperty("id").GetGuid() == legacyId);

        var again = await session.PostWithCookiesAsync(RemoveRoles(legacyId), new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("access_not_active", await ErrorCodeAsync(again));
    }

    [Fact]
    public async Task Time_bound_requests_are_not_handled_as_legacy()
    {
        var role = await CreateRoleAsync("legacy-timebound");
        var subject = await CreateSubjectAsync(role.Name!);
        var timeBoundId = await SeedTimeBoundApprovalAsync(subject.Id, [role.Id], DateTime.UtcNow.AddHours(4));

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var response = await session.PostWithCookiesAsync(RemoveRoles(timeBoundId), new { });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("access_request_not_legacy", await ErrorCodeAsync(response));
        Assert.Equal(new[] { role.Name! }, await RolesOfAsync(subject.Id));
        Assert.Null((await LoadRequestAsync(timeBoundId)).AccessRevokedAt);
    }

    [Fact]
    public async Task Role_also_asked_for_by_an_active_time_bound_request_is_kept_and_handed_over()
    {
        var shared = await CreateRoleAsync("legacy-shared");
        var subject = await CreateSubjectAsync(shared.Name!);
        var legacyId = await SeedLegacyApprovalAsync(subject.Id, [shared.Id], Guid.NewGuid().ToString());
        // Approved while the legacy role was already held, so it recorded no grant for it.
        var activeId = await SeedTimeBoundApprovalAsync(subject.Id, [shared.Id], DateTime.UtcNow.AddHours(4));

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var response = await session.PostWithCookiesAsync(RemoveRoles(legacyId), new { });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(body.GetProperty("removedRoles").EnumerateArray());
        Assert.Equal(new[] { shared.Name! }, body.GetProperty("retainedRoles").EnumerateArray().Select(role => role.GetString()!));
        Assert.Equal(new[] { shared.Name! }, await RolesOfAsync(subject.Id));
        Assert.Equal(new[] { shared.Id }, AccessRequestGrantService.ParseRoleIds((await LoadRequestAsync(activeId)).GrantedRoleIdsJson));
        Assert.NotNull((await LoadRequestAsync(legacyId)).AccessRevokedAt);
    }

    private async Task<Guid> SeedLegacyApprovalAsync(Guid subjectUserId, Guid[] roleIds, string approvedBy, DateTime? revokedAt = null)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var decidedAt = DateTime.UtcNow.AddDays(-30);
        var item = new AccessRequest
        {
            SubjectUserId = subjectUserId,
            RequestedBy = Guid.NewGuid().ToString(),
            RoleIdsJson = JsonSerializer.Serialize(roleIds.Select(id => id.ToString("D")).ToArray()),
            Reason = "Approved before time-bound access existed",
            Status = "approved",
            ApprovedBy = approvedBy,
            RequestedAt = decidedAt.AddHours(-1),
            DecidedAt = decidedAt,
            ExpiresAt = decidedAt.AddHours(23),
            AccessRevokedAt = revokedAt
        };
        db.AccessRequests.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task<Guid> SeedTimeBoundApprovalAsync(Guid subjectUserId, Guid[] roleIds, DateTime accessExpiresAt)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = DateTime.UtcNow;
        var item = new AccessRequest
        {
            SubjectUserId = subjectUserId,
            RequestedBy = Guid.NewGuid().ToString(),
            RoleIdsJson = JsonSerializer.Serialize(roleIds.Select(id => id.ToString("D")).ToArray()),
            Reason = "Time-bound access request",
            Status = "approved",
            ApprovedBy = Guid.NewGuid().ToString(),
            RequestedAt = now.AddMinutes(-10),
            DecidedAt = now.AddMinutes(-5),
            ExpiresAt = now.AddHours(8),
            AccessDurationHours = 8,
            GrantedRoleIdsJson = "[]",
            AccessExpiresAt = accessExpiresAt
        };
        db.AccessRequests.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task<AccessRequest> LoadRequestAsync(Guid requestId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>()
            .AccessRequests.AsNoTracking().SingleAsync(request => request.Id == requestId);
    }

    private async Task<Role> CreateRoleAsync(string prefix)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
        var role = new Role { Name = $"{prefix}-{Guid.NewGuid():N}" };
        Assert.True((await roleManager.CreateAsync(role)).Succeeded);
        return role;
    }

    private async Task<User> CreateSubjectAsync(params string[] roleNames)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var email = $"legacy-subject-{Guid.NewGuid():N}@example.test";
        var subject = new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Legacy", LastName = "Subject" };
        Assert.True((await userManager.CreateAsync(subject, "LegacySubject!12345")).Succeeded);
        if (roleNames.Length > 0)
            Assert.True((await userManager.AddToRolesAsync(subject, roleNames)).Succeeded);
        return subject;
    }

    private async Task<string[]> RolesOfAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var user = await userManager.FindByIdAsync(userId.ToString());
        return (await userManager.GetRolesAsync(user!)).OrderBy(name => name).ToArray();
    }

    private async Task<string?> SecurityStampAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        return (await userManager.FindByIdAsync(userId.ToString()))!.SecurityStamp;
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("errorCode", out var code) ? code.GetString() : null;
}
