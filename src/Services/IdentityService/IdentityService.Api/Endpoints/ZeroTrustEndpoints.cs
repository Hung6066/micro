using System.Text.Json;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.DevicePosture;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Zero Trust 3.7 (scorecard) and 3.6 (quarterly access review inventory).
/// Mapped on the super-admin /api/v1/admin/iam group; read only.
/// </summary>
public static class ZeroTrustEndpoints
{
    public sealed record ScorecardMetric(
        string Key, string Label, string Pillar, double Value, string Unit, double Target, string Status, string? Detail);

    public sealed record Scorecard(DateTime GeneratedAt, string Overall, IReadOnlyList<ScorecardMetric> Metrics);

    public static void MapZeroTrustEndpoints(this RouteGroupBuilder iam)
    {
        iam.MapGet("/zero-trust/scorecard", GetScorecard);
        iam.MapGet("/zero-trust/access-review-inventory", GetAccessReviewInventory);
        iam.MapOperatorDeviceAdminEndpoints();
        iam.MapAccessReviewMinutesEndpoints();
    }

    public static async Task<IResult> GetScorecard(
        IdentityDbContext db, IConfiguration configuration, IConnectionMultiplexer redis, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await ZeroTrustScorecardBuilder.BuildAsync(db, configuration, redis, clock, ct));

    /// <summary>
    /// What a quarterly review signs off: privileged people and their factors, the
    /// operations groups, agent root devices, workload roles and standing grants.
    /// </summary>
    public static async Task<IResult> GetAccessReviewInventory(
        IdentityDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var quarterStart = QuarterStart(now);
        var privileged = await new PrivilegedPasskeyPolicy(db, configuration).ListAsync(ct);
        var privilegedIds = privileged.Select(account => account.UserId).ToArray();
        var decisions = privilegedIds.Length == 0
            ? []
            : await db.AccessReviews.AsNoTracking()
                .Where(review => privilegedIds.Contains(review.SubjectUserId) && review.CreatedAt >= quarterStart)
                .Select(review => new { review.SubjectUserId, review.Status, review.DecidedAt, review.DueAt })
                .ToListAsync(ct);
        var postureOptions = OperatorDevicePostureOptions.From(configuration);
        var operatorDevices = await db.OperatorDevices.AsNoTracking()
            .OrderBy(device => device.OwnerUserId).ThenBy(device => device.Name)
            .ToListAsync(ct);
        var deviceOwners = await OperatorDeviceEndpoints.OwnerEmailsAsync(db, operatorDevices, ct);

        return Results.Ok(new
        {
            generatedAt = DateTime.SpecifyKind(now, DateTimeKind.Utc),
            quarter = $"{quarterStart:yyyy}-Q{(quarterStart.Month - 1) / 3 + 1}",
            privilegedAccounts = privileged.Select(account => new
            {
                account.UserId,
                account.Email,
                account.IsSuperAdmin,
                account.Groups,
                account.Passkeys,
                account.HasTotp,
                account.LastLoginAt,
                reviewsThisQuarter = decisions.Where(item => item.SubjectUserId == account.UserId)
                    .Select(item => new { item.Status, item.DecidedAt, item.DueAt })
            }),
            agentRootDevices = await db.AgentRootDevices.AsNoTracking().OrderBy(device => device.Name)
                .Select(device => new { device.Id, device.Name, device.ClientId, device.IsActive, device.AddedByEmail, device.AddedAt, device.LastFetchedAt })
                .ToListAsync(ct),
            operatorDevices = operatorDevices.Select(device => new
            {
                device.Id,
                device.OwnerUserId,
                ownerEmail = deviceOwners.GetValueOrDefault(device.OwnerUserId),
                device.Name,
                device.Platform,
                device.Fingerprint,
                device.IsEnabled,
                device.EnrolledAt,
                device.LastReportAt,
                device.PostureStatus,
                freshPass = device.IsEnabled &&
                            OperatorDevicePostureEvaluator.IsFreshPass(device.PostureStatus, device.LastReportAt, postureOptions, now)
            }),
            workloadRoles = await db.IamWorkloadRoles.AsNoTracking().Where(role => role.IsActive).OrderBy(role => role.Key)
                .Select(role => new { role.Id, role.Key, role.Audience })
                .ToListAsync(ct),
            liveAgentRootGrants = await db.AgentRootGrants.AsNoTracking()
                .Where(grant => grant.Status == AgentRootGrant.StatusIssued && grant.RevokedAt == null && grant.ValidBefore > now)
                .Select(grant => new { grant.Id, grant.RequestedByEmail, grant.ApprovedByEmail, grant.ValidBefore })
                .ToListAsync(ct),
            liveBreakGlass = await db.BreakGlassRequests.AsNoTracking()
                .Where(item => item.Status == "approved" && item.RevokedAt == null && item.ExpiresAt > now)
                .Select(item => new { item.Id, item.SubjectUserId, item.PermissionCode, item.ExpiresAt })
                .ToListAsync(ct)
        });
    }

    internal static DateTime QuarterStart(DateTime now) =>
        new(now.Year, (now.Month - 1) / 3 * 3 + 1, 1, 0, 0, 0, DateTimeKind.Utc);
}
