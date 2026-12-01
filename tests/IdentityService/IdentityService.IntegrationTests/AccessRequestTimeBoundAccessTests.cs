using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Jobs;
using His.Hope.IdentityService.Api.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Access requests grant time-bound access: approval adds only the missing requested roles and
/// keeps the subject's other roles; the expiry sweep and early revocation remove exactly the
/// roles the request added.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class AccessRequestTimeBoundAccessTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Approval_adds_only_missing_requested_roles_and_keeps_existing_roles()
    {
        var existingRole = await CreateRoleAsync("jit-existing");
        var requestedRole = await CreateRoleAsync("jit-requested");
        var otherRole = await CreateRoleAsync("jit-other");
        var subject = await CreateSubjectAsync(existingRole.Name!, otherRole.Name!);
        var requestId = await SeedPendingRequestAsync(subject.Id, [requestedRole.Id, existingRole.Id], durationHours: 4);

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var approve = await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/approve", new { });

        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(new[] { existingRole.Name!, otherRole.Name!, requestedRole.Name! }.OrderBy(name => name),
            (await RolesOfAsync(subject.Id)).OrderBy(name => name));
        var stored = await LoadRequestAsync(requestId);
        Assert.Equal("approved", stored.Status);
        Assert.Equal(new[] { requestedRole.Id }, AccessRequestGrantService.ParseRoleIds(stored.GrantedRoleIdsJson));
        Assert.NotNull(stored.DecidedAt);
        Assert.Equal(stored.DecidedAt!.Value.AddHours(4), stored.AccessExpiresAt);
        Assert.Null(stored.AccessRevokedAt);

        var list = await session.GetWithCookiesAsync(IdentityApiRoutes.AdminAccessRequests);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listed = (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == requestId);
        Assert.Contains(requestedRole.Id.ToString("D"), listed.GetProperty("grantedRoleIdsJson").GetString());
        Assert.Equal(JsonValueKind.String, listed.GetProperty("accessExpiresAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("accessRevokedAt").ValueKind);
        Assert.Equal(4, listed.GetProperty("accessDurationHours").GetInt32());
    }

    [Fact]
    public async Task Create_records_the_access_duration_and_keeps_the_pending_deadline()
    {
        var role = await CreateRoleAsync("jit-create");
        var subject = await CreateSubjectAsync();
        using var session = await fixture.CreateAuthenticatedSessionAsync();

        var create = await session.PostWithCookiesAsync(IdentityApiRoutes.AdminAccessRequests, new
        {
            subjectUserId = subject.Id,
            roleIds = new[] { role.Id.ToString("D") },
            reason = "Time-bound access duration coverage",
            expiryHours = 500
        });

        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var stored = await LoadRequestAsync(id);
        Assert.Equal(72, stored.AccessDurationHours);
        Assert.Equal(TimeSpan.FromHours(72), stored.ExpiresAt - stored.RequestedAt);
        Assert.Null(stored.AccessExpiresAt);
        Assert.Null(stored.GrantedRoleIdsJson);
    }

    [Fact]
    public async Task Expiry_sweep_removes_only_the_roles_the_request_added()
    {
        var existingRole = await CreateRoleAsync("jit-keep");
        var requestedRole = await CreateRoleAsync("jit-expire");
        var subject = await CreateSubjectAsync(existingRole.Name!);
        var requestId = await SeedPendingRequestAsync(subject.Id, [requestedRole.Id, existingRole.Id]);
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        Assert.Equal(HttpStatusCode.OK,
            (await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/approve", new { })).StatusCode);
        var stampBefore = await SecurityStampAsync(subject.Id);

        await ExpireAsync(requestId);
        Assert.True(await RunExpirySweepAsync() >= 1);

        Assert.Equal(new[] { existingRole.Name! }, await RolesOfAsync(subject.Id));
        var stored = await LoadRequestAsync(requestId);
        Assert.NotNull(stored.AccessRevokedAt);
        Assert.Equal("approved", stored.Status);
        Assert.NotEqual(stampBefore, await SecurityStampAsync(subject.Id));
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
            item.Action == "AUTHZ_ACCESS_EXPIRE" && item.ResourceId == requestId.ToString() &&
            item.UserId == AccessRequestGrantService.ExpiryActor));

        // Idempotent: a second sweep leaves the closed request alone.
        await RunExpirySweepAsync();
        Assert.Equal(stored.AccessRevokedAt, (await LoadRequestAsync(requestId)).AccessRevokedAt);
    }

    [Fact]
    public async Task Role_also_requested_by_another_active_request_survives_until_that_request_ends()
    {
        var sharedRole = await CreateRoleAsync("jit-shared");
        var subject = await CreateSubjectAsync();
        var first = await SeedPendingRequestAsync(subject.Id, [sharedRole.Id]);
        var second = await SeedPendingRequestAsync(subject.Id, [sharedRole.Id]);
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        Assert.Equal(HttpStatusCode.OK,
            (await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(first)}/approve", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(second)}/approve", new { })).StatusCode);
        Assert.Empty(AccessRequestGrantService.ParseRoleIds((await LoadRequestAsync(second)).GrantedRoleIdsJson));

        await ExpireAsync(first);
        await RunExpirySweepAsync();

        Assert.Equal(new[] { sharedRole.Name! }, await RolesOfAsync(subject.Id));
        Assert.NotNull((await LoadRequestAsync(first)).AccessRevokedAt);
        // The still-active request takes the role over, so it is removed when that one ends.
        Assert.Equal(new[] { sharedRole.Id }, AccessRequestGrantService.ParseRoleIds((await LoadRequestAsync(second)).GrantedRoleIdsJson));

        await ExpireAsync(second);
        await RunExpirySweepAsync();

        Assert.Empty(await RolesOfAsync(subject.Id));
        Assert.NotNull((await LoadRequestAsync(second)).AccessRevokedAt);
    }

    [Fact]
    public async Task Early_revoke_removes_only_added_roles_and_needs_fresh_mfa()
    {
        var existingRole = await CreateRoleAsync("jit-revoke-keep");
        var requestedRole = await CreateRoleAsync("jit-revoke");
        var subject = await CreateSubjectAsync(existingRole.Name!);
        var requestId = await SeedPendingRequestAsync(subject.Id, [requestedRole.Id]);
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        Assert.Equal(HttpStatusCode.OK,
            (await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/approve", new { })).StatusCode);

        using (var passwordOnly = fixture.CreateSessionClient())
        {
            Assert.Equal(HttpStatusCode.OK,
                (await passwordOnly.LoginAsync(IdentityTestCredentials.Email, IdentityTestCredentials.Password)).StatusCode);
            var refused = await passwordOnly.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/revoke", new { });
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("step_up_required", await ErrorCodeAsync(refused));
        }
        using (var stale = fixture.CreateSessionClient())
        {
            stale.SetBearerToken(await fixture.CreateFreshMfaAdminTokenAsync(["pwd", "otp"], DateTimeOffset.UtcNow.AddMinutes(-20).ToUnixTimeSeconds()));
            Assert.Equal(HttpStatusCode.Forbidden,
                (await stale.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/revoke", new { })).StatusCode);
        }
        Assert.Contains(requestedRole.Name!, await RolesOfAsync(subject.Id));

        var revoke = await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/revoke", new { });

        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        var body = await revoke.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { requestedRole.Name! }, body.GetProperty("removedRoles").EnumerateArray().Select(item => item.GetString()!));
        Assert.Equal(new[] { existingRole.Name! }, await RolesOfAsync(subject.Id));
        var stored = await LoadRequestAsync(requestId);
        Assert.NotNull(stored.AccessRevokedAt);
        Assert.True(stored.AccessRevokedAt < stored.AccessExpiresAt);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
                item.Action == "AUTHZ_ACCESS_REVOKE" && item.ResourceId == requestId.ToString()));
        }

        var again = await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/revoke", new { });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("access_not_active", await ErrorCodeAsync(again));
    }

    [Fact]
    public async Task Requester_cannot_approve_their_own_access_request()
    {
        var role = await CreateRoleAsync("jit-maker");
        var subject = await CreateSubjectAsync();
        var requestId = await SeedPendingRequestAsync(subject.Id, [role.Id], requestedBy: IdentityTestData.AdminId.ToString());
        using var session = await fixture.CreateAuthenticatedSessionAsync();

        var approve = await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/approve", new { });

        Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
        Assert.Equal("maker_checker_conflict", await ErrorCodeAsync(approve));
        Assert.Equal("pending", (await LoadRequestAsync(requestId)).Status);
        Assert.Empty(await RolesOfAsync(subject.Id));
    }

    [Fact]
    public async Task Legacy_approved_requests_are_never_revoked_automatically_or_early()
    {
        var role = await CreateRoleAsync("jit-legacy");
        var subject = await CreateSubjectAsync(role.Name!);
        var legacyId = Guid.NewGuid();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.AccessRequests.Add(new AccessRequest
            {
                Id = legacyId,
                SubjectUserId = subject.Id,
                RequestedBy = Guid.NewGuid().ToString(),
                RoleIdsJson = JsonSerializer.Serialize(new[] { role.Id.ToString("D") }),
                Reason = "Approved before time-bound access existed",
                Status = "approved",
                ApprovedBy = Guid.NewGuid().ToString(),
                RequestedAt = DateTime.UtcNow.AddDays(-10),
                DecidedAt = DateTime.UtcNow.AddDays(-10),
                ExpiresAt = DateTime.UtcNow.AddDays(-9)
            });
            await db.SaveChangesAsync();
        }

        await RunExpirySweepAsync();
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var revoke = await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(legacyId)}/revoke", new { });

        Assert.Equal(HttpStatusCode.Conflict, revoke.StatusCode);
        Assert.Equal("access_request_legacy", await ErrorCodeAsync(revoke));
        Assert.Equal(new[] { role.Name! }, await RolesOfAsync(subject.Id));
        Assert.Null((await LoadRequestAsync(legacyId)).AccessRevokedAt);
    }

    [Fact]
    public async Task Access_review_expiry_still_closes_when_a_reviewed_role_was_already_removed_by_an_expired_grant()
    {
        var jitRole = await CreateRoleAsync("jit-reviewed");
        var standingRole = await CreateRoleAsync("jit-standing");
        var subject = await CreateSubjectAsync(standingRole.Name!);
        var requestId = await SeedPendingRequestAsync(subject.Id, [jitRole.Id]);
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        Assert.Equal(HttpStatusCode.OK,
            (await session.PostWithCookiesAsync($"{IdentityApiRoutes.AdminAccessRequest(requestId)}/approve", new { })).StatusCode);
        var reviewId = Guid.NewGuid();
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.AccessReviews.Add(new AccessReview
            {
                Id = reviewId,
                SubjectUserId = subject.Id,
                Reviewer = "different-reviewer",
                RoleIdsJson = JsonSerializer.Serialize(new[] { jitRole.Id.ToString(), standingRole.Id.ToString() }),
                DueAt = DateTime.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }
        await ExpireAsync(requestId);
        await RunExpirySweepAsync();
        Assert.Equal(new[] { standingRole.Name! }, await RolesOfAsync(subject.Id));

        var reviewWorker = new AccessReviewExpiryWorker(
            fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            fixture.Services.GetRequiredService<IdentityRedisLock>(),
            NullLogger<AccessReviewExpiryWorker>.Instance);
        await reviewWorker.ExpireReviewsAsync(CancellationToken.None);

        Assert.Empty(await RolesOfAsync(subject.Id));
        await using var check = fixture.Services.CreateAsyncScope();
        Assert.Equal("expired", (await check.ServiceProvider.GetRequiredService<IdentityDbContext>()
            .AccessReviews.AsNoTracking().SingleAsync(item => item.Id == reviewId)).Status);
    }

    [Fact]
    public async Task Expiry_worker_skips_when_another_replica_holds_the_sweep_lock()
    {
        var distributedLock = fixture.Services.GetRequiredService<IdentityRedisLock>();
        await using var heldLease = await distributedLock.TryAcquireAsync(AccessRequestExpiryWorker.SweepLockKey, TimeSpan.FromMinutes(1));
        Assert.NotNull(heldLease);

        var worker = new AccessRequestExpiryWorker(
            fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            distributedLock,
            NullLogger<AccessRequestExpiryWorker>.Instance);

        Assert.Equal(0, await worker.RevokeExpiredAsync(CancellationToken.None));
    }

    private async Task<int> RunExpirySweepAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AccessRequestGrantService>()
            .RevokeExpiredAsync(DateTime.UtcNow, CancellationToken.None);
    }

    private async Task ExpireAsync(Guid requestId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var item = await db.AccessRequests.SingleAsync(request => request.Id == requestId);
        item.AccessExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
    }

    private async Task<AccessRequest> LoadRequestAsync(Guid requestId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>()
            .AccessRequests.AsNoTracking().SingleAsync(request => request.Id == requestId);
    }

    private async Task<Guid> SeedPendingRequestAsync(Guid subjectUserId, Guid[] roleIds, int durationHours = 8, string? requestedBy = null)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = DateTime.UtcNow;
        var item = new AccessRequest
        {
            SubjectUserId = subjectUserId,
            RequestedBy = requestedBy ?? Guid.NewGuid().ToString(),
            RoleIdsJson = JsonSerializer.Serialize(roleIds.Select(id => id.ToString("D")).ToArray()),
            Reason = "Seeded time-bound access request",
            Status = "pending",
            RequestedAt = now,
            ExpiresAt = now.AddHours(durationHours),
            AccessDurationHours = durationHours
        };
        db.AccessRequests.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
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
        var email = $"jit-subject-{Guid.NewGuid():N}@example.test";
        var subject = new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Jit", LastName = "Subject" };
        Assert.True((await userManager.CreateAsync(subject, "JitSubject!12345")).Succeeded);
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
