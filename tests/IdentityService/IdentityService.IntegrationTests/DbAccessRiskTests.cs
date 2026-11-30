using System.Security.Claims;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.DbAccess;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Application.DbAccess;
using His.Hope.IdentityService.Application.Risk;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>Design section 9: gateway risk events -> 3.5 step-up demand and 3.4 auto-revoke.</summary>
[Collection("IdentityServiceIntegration")]
public sealed class DbAccessRiskTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Report_mode_records_the_decision_once_and_keeps_grants()
    {
        var userId = Guid.NewGuid();
        var grant = await SeedActiveGrantAsync(userId);
        var events = HighRisk(userId, grant.Id);
        var settings = new DbAccessRiskOptions { Mode = DbAccessRiskMode.Report };

        await using var scope = fixture.Services.CreateAsyncScope();
        var first = await DbAccessRiskWorker.ProcessAsync(scope.ServiceProvider, events, settings, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal("would_revoke", Assert.Single(first).Decision);
        var again = await DbAccessRiskWorker.ProcessAsync(scope.ServiceProvider, events, settings, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Empty(again);

        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(DbAccessGrant.StatusActive, (await db.DbAccessGrants.AsNoTracking().SingleAsync(item => item.Id == grant.Id)).Status);
        Assert.Equal(1, await db.SecurityEvents.AsNoTracking().CountAsync(item => item.UserId == userId && item.EventType == DbAccessRiskWorker.EventType));
        var recorded = await db.SecurityEvents.AsNoTracking().SingleAsync(item => item.UserId == userId && item.EventType == DbAccessRiskWorker.EventType);
        // The Risk page reads the same details shape as sign-in risk events.
        var details = RiskEventDetails.TryParse(recorded.Details);
        Assert.NotNull(details);
        Assert.Equal("high", details!.Risk.Band);
        Assert.Equal(75, details.Risk.Score);
        Assert.Equal("would_revoke", details.Outcome);
    }

    [Fact]
    public async Task Enforce_mode_revokes_open_grants_and_demands_a_step_up()
    {
        var userId = Guid.NewGuid();
        var grant = await SeedActiveGrantAsync(userId);
        var other = await SeedActiveGrantAsync(Guid.NewGuid());
        var settings = new DbAccessRiskOptions { Mode = DbAccessRiskMode.Enforce };

        await using var scope = fixture.Services.CreateAsyncScope();
        var outcome = Assert.Single(await DbAccessRiskWorker.ProcessAsync(scope.ServiceProvider, HighRisk(userId, grant.Id), settings,
            DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Equal("revoked", outcome.Decision);
        Assert.Equal(1, outcome.RevokedGrants);

        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var stored = await db.DbAccessGrants.AsNoTracking().SingleAsync(item => item.Id == grant.Id);
        Assert.Equal(DbAccessGrant.StatusRevoked, stored.Status);
        Assert.StartsWith("Automated: database access risk score", stored.CloseReason);
        Assert.Equal(DbAccessGrant.StatusActive, (await db.DbAccessGrants.AsNoTracking().SingleAsync(item => item.Id == other.Id)).Status);
        Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(item =>
            item.Action == "AUTHZ_DB_ACCESS_GRANT_AUTO_REVOKE" && item.ResourceId == grant.Id.ToString("D")));
        Assert.Equal("revoked", (await StatusAsync(db, grant.Id)));
        if (scope.ServiceProvider.GetService<ISessionRiskStore>() is { } store)
            Assert.NotNull(await store.GetStepUpDemandAsync(userId));
    }

    [Fact]
    public async Task Medium_score_in_enforce_only_demands_a_step_up()
    {
        var userId = Guid.NewGuid();
        var grant = await SeedActiveGrantAsync(userId);
        await using var scope = fixture.Services.CreateAsyncScope();
        var events = new[]
        {
            Event(userId, grant.Id, "repeated_blocks", 25),
            Event(userId, grant.Id, "export", 15),
        };
        var outcome = Assert.Single(await DbAccessRiskWorker.ProcessAsync(scope.ServiceProvider, events,
            new DbAccessRiskOptions { Mode = DbAccessRiskMode.Enforce }, DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Equal("step_up_required", outcome.Decision);
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(DbAccessGrant.StatusActive, (await db.DbAccessGrants.AsNoTracking().SingleAsync(item => item.Id == grant.Id)).Status);
    }

    [Fact]
    public async Task Workload_revoke_needs_a_reason_and_can_target_one_database()
    {
        var keep = await SeedActiveGrantAsync(Guid.NewGuid(), db: "itest_keep_db");
        var hit = await SeedActiveGrantAsync(Guid.NewGuid(), db: "itest_hit_db");
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        var noReason = await DbAccessGatewayEndpoints.RevokeForWorkload(new DbAccessGatewayEndpoints.AutomatedRevokeRequest(" ", null, null),
            Workload(), db, clock, CancellationToken.None);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsAssignableFrom<IStatusCodeHttpResult>(noReason).StatusCode);

        var result = Assert.IsType<Ok<DbAccessGatewayEndpoints.AutomatedRevokeResponse>>(await DbAccessGatewayEndpoints.RevokeForWorkload(
            new DbAccessGatewayEndpoints.AutomatedRevokeRequest("automated: FalcoCritical on pg-53", null, "itest_hit_db"),
            Workload(), db, clock, CancellationToken.None)).Value!;
        Assert.Equal(1, result.RevokedGrants);
        Assert.Equal(hit.Id.ToString("D"), Assert.Single(result.Grants).Id);
        Assert.Equal("revoked", await StatusAsync(db, hit.Id));
        Assert.Equal("active", await StatusAsync(db, keep.Id));

        var listed = Assert.IsType<Ok<DbAccessGatewayEndpoints.OpenGrantDto[]>>(
            await DbAccessGatewayEndpoints.ListOpenForWorkload(Workload(), db, clock, CancellationToken.None)).Value!;
        Assert.Contains(listed, item => item.Id == keep.Id.ToString("D"));
        Assert.DoesNotContain(listed, item => item.Id == hit.Id.ToString("D"));
    }

    [Fact]
    public async Task Revoke_api_rejects_anonymous_callers()
    {
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized,
            (await fixture.AnonymousClient.GetAsync(IdentityApiRoutes.OpenShipDbAccessActiveGrants)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized,
            (await fixture.AnonymousClient.PostAsync(IdentityApiRoutes.OpenShipDbAccessRevokeGrants, content: null)).StatusCode);
    }

    private static DbAccessRiskEvent Event(Guid userId, Guid grantId, string risk, int score) =>
        new(DateTimeOffset.UtcNow.AddMinutes(-2), userId.ToString("D"), "risky@example.test", grantId.ToString("D"), "osdb_x",
            risk, score, "session-1", null);

    private static DbAccessRiskEvent[] HighRisk(Guid userId, Guid grantId) =>
    [
        Event(userId, grantId, "unmasked_secret", 30),
        Event(userId, grantId, "row_threshold", 20),
        Event(userId, grantId, "export", 15),
        Event(userId, grantId, "off_hours", 10),
    ];

    private static async Task<string> StatusAsync(IdentityDbContext db, Guid id)
    {
        var result = await DbAccessGatewayEndpoints.GetGrant(id.ToString("D"), db, TimeProvider.System, CancellationToken.None);
        return Assert.IsType<Ok<DbAccessGatewayEndpoints.GrantStatusResponse>>(result).Value!.Status;
    }

    private async Task<DbAccessGrant> SeedActiveGrantAsync(Guid userId, string db = "osdb_x")
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var now = DateTime.UtcNow;
        var grant = new DbAccessGrant
        {
            Id = Guid.NewGuid(), DatabaseId = Guid.NewGuid(), DbName = db, DataClass = "sensitive", Level = "read",
            Reason = "Risk test grant", DurationMinutes = 60, RequiredApprovals = 1, ApproverGroupKey = DbAccessPolicy.DefaultApproverGroup,
            Status = DbAccessGrant.StatusActive, RequestedBy = userId, RequestedByEmail = "risky@example.test",
            RequestedAt = now.AddMinutes(-10), PendingUntil = now.AddMinutes(50), ActivatedAt = now.AddMinutes(-5), ExpiresAt = now.AddMinutes(55),
        };
        context.DbAccessGrants.Add(grant);
        await context.SaveChangesAsync();
        return grant;
    }

    private static DefaultHttpContext Workload() => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "openship-platform"),
            new Claim("client_id", "openship-platform"),
            new Claim("principal_type", "workload"),
            new Claim("scope", IdentityApiRoutes.OpenShipDbAccessRevokeScope),
        ], "test")),
    };
}
