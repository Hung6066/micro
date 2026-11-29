using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Api.Jobs;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>Zero Trust 3.6: quarterly review campaign and signed minutes.</summary>
[Collection("IdentityServiceIntegration")]
public sealed class ZeroTrustAccessReviewTests(IdentityServiceTestFixture fixture)
{
    private const string Minutes = IdentityApiRoutes.AdminIam + AccessReviewMinutesEndpoints.Segment;

    [Fact]
    public async Task Quarterly_campaign_opens_one_review_per_privileged_account_and_an_overdue_one_never_strips_access()
    {
        var quarterStart = AccessReviewQuarterlyCampaignWorker.QuarterStart(DateTime.UtcNow);
        var (opsUserId, roleName) = await CreateOpsUserWithRoleAsync();
        var worker = ActivatorUtilities.CreateInstance<AccessReviewQuarterlyCampaignWorker>(fixture.Services);
        try
        {
            var created = await worker.OpenQuarterlyReviewsAsync(CancellationToken.None);
            Assert.True(created >= 1);
            Assert.Equal(0, await worker.OpenQuarterlyReviewsAsync(CancellationToken.None));

            await using (var scope = fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
                var privileged = await new PrivilegedPasskeyPolicy(db, scope.ServiceProvider.GetRequiredService<IConfiguration>()).ListAsync();
                Assert.Contains(privileged, account => account.UserId == opsUserId);
                foreach (var account in privileged)
                {
                    var reviews = await db.AccessReviews.AsNoTracking()
                        .Where(review => review.SubjectUserId == account.UserId && review.CreatedAt >= quarterStart).ToListAsync();
                    Assert.NotEmpty(reviews);
                    Assert.True(reviews.Count(review => review.Reviewer == AccessReviewQuarterlyCampaignWorker.Reviewer) <= 1);
                }
                var mine = await db.AccessReviews.SingleAsync(review =>
                    review.SubjectUserId == opsUserId && review.Reviewer == AccessReviewQuarterlyCampaignWorker.Reviewer);
                Assert.Equal("pending", mine.Status);
                Assert.Equal("[]", mine.RoleIdsJson);

                // Let it run past its due date.
                mine.DueAt = DateTime.UtcNow.AddMinutes(-1);
                await db.SaveChangesAsync();
            }

            var expiry = new AccessReviewExpiryWorker(
                fixture.Services.GetRequiredService<IServiceScopeFactory>(),
                fixture.Services.GetRequiredService<IdentityRedisLock>(),
                NullLogger<AccessReviewExpiryWorker>.Instance);
            await expiry.ExpireReviewsAsync(CancellationToken.None);

            await using (var scope = fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
                var review = await db.AccessReviews.AsNoTracking().SingleAsync(item =>
                    item.SubjectUserId == opsUserId && item.Reviewer == AccessReviewQuarterlyCampaignWorker.Reviewer);
                Assert.Equal("overdue", review.Status);
                var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                Assert.True(await userManager.IsInRoleAsync((await userManager.FindByIdAsync(opsUserId.ToString()))!, roleName));
                Assert.True(await db.IamGroupMemberships.AnyAsync(item => item.UserId == opsUserId));
                Assert.True(await db.SecuritySignalOutbox.AsNoTracking().AnyAsync(item =>
                    item.EventType == AccessReviewExpiryWorker.QuarterlyOverdueSignal && item.Subject == opsUserId.ToString("D")));
                Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
                    item.Action == "AUTHZ_REVIEW_OVERDUE" && item.ResourceId == review.Id.ToString("D")));
            }
        }
        finally
        {
            await using var cleanup = fixture.Services.CreateAsyncScope();
            var db = cleanup.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.AccessReviews.Where(review => review.Reviewer == AccessReviewQuarterlyCampaignWorker.Reviewer).ExecuteDeleteAsync();
            await db.IamGroupMemberships.Where(item => item.UserId == opsUserId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public void Quarterly_campaign_is_disabled_by_default()
    {
        var worker = ActivatorUtilities.CreateInstance<AccessReviewQuarterlyCampaignWorker>(fixture.Services);
        Assert.False(worker.Enabled);
    }

    [Fact]
    public async Task Minutes_digest_changes_with_a_decision_and_each_admin_signs_a_quarter_once()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var first = await GetMinutesAsync(session);
        var quarter = first.GetProperty("quarter").GetString()!;
        var firstDigest = first.GetProperty("digest").GetString()!;
        Assert.Matches("^[0-9a-f]{64}$", firstDigest);
        Assert.Equal(firstDigest, (await GetMinutesAsync(session)).GetProperty("digest").GetString());
        Assert.Equal(JsonValueKind.Array, first.GetProperty("content").GetProperty("decisions").ValueKind);

        var reviewIds = new List<Guid> { await AddDecisionAsync("certified") };
        try
        {
            var second = await GetMinutesAsync(session);
            var secondDigest = second.GetProperty("digest").GetString()!;
            Assert.NotEqual(firstDigest, secondDigest);
            var decision = Assert.Single(second.GetProperty("content").GetProperty("decisions").EnumerateArray(),
                item => item.GetProperty("reviewId").GetGuid() == reviewIds[0]);
            Assert.Equal("certified", decision.GetProperty("decision").GetString());
            Assert.Equal(IdentityTestData.AdminId.ToString("D"), decision.GetProperty("decidedBy").GetString());

            // Signing a digest that is no longer current is refused.
            var stale = await session.PostWithCookiesAsync($"{Minutes}/sign-off", new { quarter, digest = firstDigest });
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Equal("minutes_changed", await ErrorCodeAsync(stale));

            var signed = await session.PostWithCookiesAsync($"{Minutes}/sign-off", new { quarter, digest = secondDigest });
            Assert.Equal(HttpStatusCode.Created, signed.StatusCode);
            var again = await session.PostWithCookiesAsync($"{Minutes}/sign-off", new { quarter, digest = secondDigest });
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            Assert.Equal("already_signed_off", await ErrorCodeAsync(again));

            var afterSignOff = await GetMinutesAsync(session);
            var signOff = Assert.Single(afterSignOff.GetProperty("signOffs").EnumerateArray());
            Assert.Equal(secondDigest, signOff.GetProperty("digest").GetString());
            Assert.True(signOff.GetProperty("matchesCurrent").GetBoolean());

            // A later decision changes the minutes: the sign-off no longer matches.
            reviewIds.Add(await AddDecisionAsync("revoked"));
            var changed = await GetMinutesAsync(session);
            Assert.False(Assert.Single(changed.GetProperty("signOffs").EnumerateArray()).GetProperty("matchesCurrent").GetBoolean());

            Assert.Equal(HttpStatusCode.BadRequest, (await session.GetWithCookiesAsync($"{Minutes}?quarter=2026-Q5")).StatusCode);
            var future = await session.PostWithCookiesAsync($"{Minutes}/sign-off", new { quarter = "2999-Q1", digest = secondDigest });
            Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);
        }
        finally
        {
            await using var cleanup = fixture.Services.CreateAsyncScope();
            var db = cleanup.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await db.AccessReviews.Where(review => reviewIds.Contains(review.Id)).ExecuteDeleteAsync();
            await db.AccessReviewSignOffs.Where(item => item.Quarter == quarter).ExecuteDeleteAsync();
        }
    }

    private static async Task<JsonElement> GetMinutesAsync(SessionClient session)
    {
        var response = await session.GetWithCookiesAsync(Minutes);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement;
    }

    /// <summary>A decided review of the current quarter with the audit row the certify/revoke endpoints write.</summary>
    private async Task<Guid> AddDecisionAsync(string status)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var review = new AccessReview
        {
            Id = Guid.NewGuid(), SubjectUserId = Guid.NewGuid(), Reviewer = "minutes-test", RoleIdsJson = "[]", Status = status,
            DecisionReason = $"minutes test {status}", CreatedAt = DateTime.UtcNow, DueAt = DateTime.UtcNow.AddDays(1), DecidedAt = DateTime.UtcNow
        };
        db.AccessReviews.Add(review);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = IdentityTestData.AdminId.ToString("D"),
            Action = status == "certified" ? "AUTHZ_REVIEW_CERTIFY" : "AUTHZ_REVIEW_REVOKE",
            ResourceType = nameof(AccessReview),
            ResourceId = review.Id.ToString("D"),
            Outcome = "success",
            Source = "authorization-control-plane"
        });
        await db.SaveChangesAsync();
        return review.Id;
    }

    private async Task<(Guid UserId, string RoleName)> CreateOpsUserWithRoleAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var roleName = $"quarterly-{suffix}";
        Assert.True((await roleManager.CreateAsync(new Role { Name = roleName })).Succeeded);
        var user = new User { UserName = $"quarterly-{suffix}@example.test", Email = $"quarterly-{suffix}@example.test", EmailConfirmed = true, IsActive = true };
        Assert.True((await userManager.CreateAsync(user, "Quarterly!12345")).Succeeded);
        Assert.True((await userManager.AddToRoleAsync(user, roleName)).Succeeded);
        var scopeId = await db.IamScopes.Select(item => item.Id).FirstAsync();
        var group = new IamGroup { Key = $"openship-ops-quarterly-{suffix}", DisplayName = "Quarterly ops", ScopeId = scopeId };
        db.IamGroups.Add(group);
        db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = user.Id });
        await db.SaveChangesAsync();
        return (user.Id, roleName);
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("errorCode", out var code) ? code.GetString() : null;
}
