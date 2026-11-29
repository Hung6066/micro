using System.Text.Json;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.DevicePosture;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using static His.Hope.IdentityService.Api.Endpoints.ZeroTrustEndpoints;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Zero Trust 3.7: computes the scorecard. Shared by the super-admin endpoint and
/// the background service that publishes it as Prometheus gauges.
/// </summary>
public static class ZeroTrustScorecardBuilder
{
    public static async Task<Scorecard> BuildAsync(
        IdentityDbContext db, IConfiguration configuration, IConnectionMultiplexer redis, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var policy = new PrivilegedPasskeyPolicy(db, configuration);
        var privileged = await policy.ListAsync(ct);
        var metrics = new List<ScorecardMetric>();

        // Identity: privileged accounts with a passkey (target 100 %).
        var withPasskey = privileged.Count(account => account.Passkeys > 0);
        var passkeyCoverage = privileged.Count == 0 ? 100 : Math.Round(100.0 * withPasskey / privileged.Count, 1);
        metrics.Add(new("privileged_passkey_coverage", "Privileged accounts with a passkey", "identity",
            passkeyCoverage, "%", 100, HigherIsBetter(passkeyCoverage, 100, 80),
            $"{withPasskey}/{privileged.Count}; policy mode {policy.Mode}"));

        var redundant = privileged.Count(account => account.Passkeys >= 2);
        var redundancy = privileged.Count == 0 ? 100 : Math.Round(100.0 * redundant / privileged.Count, 1);
        metrics.Add(new("privileged_passkey_redundancy", "Privileged accounts with two or more passkeys", "identity",
            redundancy, "%", 100, HigherIsBetter(redundancy, 100, 50), $"{redundant}/{privileged.Count}"));

        var activeUsers = await db.Users.AsNoTracking().CountAsync(user => user.IsActive, ct);
        var mfaUsers = await (
            from user in db.Users.AsNoTracking()
            where user.IsActive && (
                db.UserMfas.Any(mfa => mfa.UserId == user.Id && mfa.IsEnabled) ||
                db.PasskeyCredentials.Any(passkey => passkey.UserId == user.Id.ToString()))
            select user.Id).CountAsync(ct);
        var mfaCoverage = activeUsers == 0 ? 100 : Math.Round(100.0 * mfaUsers / activeUsers, 1);
        metrics.Add(new("mfa_coverage", "Active accounts with a second factor", "identity",
            mfaCoverage, "%", 100, HigherIsBetter(mfaCoverage, 95, 80), $"{mfaUsers}/{activeUsers}"));

        // Devices: agent root devices that are registered but no longer fetching.
        var devices = await db.AgentRootDevices.AsNoTracking().Where(device => device.IsActive)
            .Select(device => device.LastFetchedAt).ToListAsync(ct);
        var staleDevices = devices.Count(lastFetched => lastFetched is null || lastFetched < now.AddDays(-30));
        metrics.Add(new("stale_agent_devices", "Active agent root devices unused for 30 days", "devices",
            staleDevices, "count", 0, LowerIsBetter(staleDevices, 0, 2), $"{staleDevices}/{devices.Count}"));

        // Devices (Zero Trust 2.3): operator device inventory and signed posture reports.
        var postureOptions = OperatorDevicePostureOptions.From(configuration);
        var operatorDevices = await db.OperatorDevices.AsNoTracking().Where(device => device.IsEnabled)
            .Select(device => new { device.OwnerUserId, device.PostureStatus, device.LastReportAt }).ToListAsync(ct);
        var privilegedWithDevice = privileged.Count(account => operatorDevices.Any(device => device.OwnerUserId == account.UserId));
        var deviceCoverage = privileged.Count == 0 ? 100 : Math.Round(100.0 * privilegedWithDevice / privileged.Count, 1);
        metrics.Add(new("privileged_device_coverage", "Privileged accounts with an enrolled device", "devices",
            deviceCoverage, "%", 100, HigherIsBetter(deviceCoverage, 100, 80),
            $"{privilegedWithDevice}/{privileged.Count}; posture mode {postureOptions.Mode}"));

        var passingDevices = operatorDevices.Count(device =>
            OperatorDevicePostureEvaluator.IsFreshPass(device.PostureStatus, device.LastReportAt, postureOptions, now));
        var passRate = operatorDevices.Count == 0 ? 100 : Math.Round(100.0 * passingDevices / operatorDevices.Count, 1);
        metrics.Add(new("device_posture_pass_rate", "Enrolled devices with a fresh passing posture report", "devices",
            passRate, "%", 100, HigherIsBetter(passRate, 100, 80),
            $"{passingDevices}/{operatorDevices.Count}; fresh within {postureOptions.MaxReportAgeMinutes} min"));

        var silentDevices = operatorDevices.Count(device => device.LastReportAt is null || device.LastReportAt < now.AddDays(-7));
        metrics.Add(new("silent_operator_devices", "Enrolled devices not reporting for 7 days", "devices",
            silentDevices, "count", 0, LowerIsBetter(silentDevices, 0, 2), $"{silentDevices}/{operatorDevices.Count}"));

        // Standing privilege: live agent root grants and break-glass grants.
        var liveGrants = await db.AgentRootGrants.AsNoTracking().CountAsync(grant =>
            grant.Status == AgentRootGrant.StatusIssued && grant.RevokedAt == null && grant.ValidBefore > now, ct);
        metrics.Add(new("live_agent_root_grants", "Agent root grants in force", "identity",
            liveGrants, "count", 0, LowerIsBetter(liveGrants, 1, 3), null));

        var liveBreakGlass = await db.BreakGlassRequests.AsNoTracking().CountAsync(item =>
            item.Status == "approved" && item.RevokedAt == null && item.ExpiresAt > now, ct);
        metrics.Add(new("live_break_glass", "Break-glass permissions in force", "identity",
            liveBreakGlass, "count", 0, LowerIsBetter(liveBreakGlass, 0, 2), null));

        // Governance: access reviews past their due date, and privileged accounts not reviewed this quarter.
        var overdueReviews = await db.AccessReviews.AsNoTracking().CountAsync(review =>
            review.Status == "overdue" || (review.Status == "pending" && review.DueAt <= now), ct);
        metrics.Add(new("overdue_access_reviews", "Access reviews past their due date", "governance",
            overdueReviews, "count", 0, LowerIsBetter(overdueReviews, 0, 3), null));

        var quarterStart = QuarterStart(now);
        var privilegedIds = privileged.Select(account => account.UserId).ToArray();
        var reviewedThisQuarter = privilegedIds.Length == 0
            ? 0
            : await db.AccessReviews.AsNoTracking()
                .Where(review => privilegedIds.Contains(review.SubjectUserId) && review.Status == "certified" && review.DecidedAt >= quarterStart)
                .Select(review => review.SubjectUserId).Distinct().CountAsync(ct);
        var reviewCoverage = privileged.Count == 0 ? 100 : Math.Round(100.0 * reviewedThisQuarter / privileged.Count, 1);
        metrics.Add(new("quarterly_review_coverage", "Privileged accounts certified this quarter", "governance",
            reviewCoverage, "%", 100, HigherIsBetter(reviewCoverage, 100, 50),
            $"{reviewedThisQuarter}/{privileged.Count} since {quarterStart:yyyy-MM-dd}"));

        // Observability: the audit hash chain was verified recently and is intact.
        var integrityJson = await redis.GetDatabase().StringGetAsync(AuditIntegrityVerifier.StatusKey);
        var integrity = integrityJson.HasValue ? JsonSerializer.Deserialize<AuditIntegrityStatus>(integrityJson.ToString()) : null;
        var integrityStatus = integrity is null
            ? "amber"
            : !integrity.IsValid ? "red"
            : integrity.CheckedAt < now.AddHours(-2) ? "amber" : "green";
        metrics.Add(new("audit_chain_integrity", "Audit hash chain verified", "observability",
            integrity is { IsValid: true } ? 1 : 0, "bool", 1, integrityStatus,
            integrity is null ? "not verified yet" : integrity.IsValid
                ? $"verified through sequence {integrity.CheckedThroughSequence} at {integrity.CheckedAt:O}"
                : $"{integrity.FailureReason} at sequence {integrity.FailedSequence}"));

        var overall = metrics.Any(metric => metric.Status == "red") ? "red"
            : metrics.Any(metric => metric.Status == "amber") ? "amber" : "green";
        return new Scorecard(DateTime.SpecifyKind(now, DateTimeKind.Utc), overall, metrics);
    }

    private static string HigherIsBetter(double value, double green, double amber) =>
        value >= green ? "green" : value >= amber ? "amber" : "red";

    private static string LowerIsBetter(double value, double green, double amber) =>
        value <= green ? "green" : value <= amber ? "amber" : "red";
}
