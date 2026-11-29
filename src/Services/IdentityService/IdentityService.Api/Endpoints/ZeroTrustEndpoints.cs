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
        return Results.Ok(new Scorecard(DateTime.SpecifyKind(now, DateTimeKind.Utc), overall, metrics));
    }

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

    private static DateTime QuarterStart(DateTime now) =>
        new(now.Year, (now.Month - 1) / 3 * 3 + 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static string HigherIsBetter(double value, double green, double amber) =>
        value >= green ? "green" : value >= amber ? "amber" : "red";

    private static string LowerIsBetter(double value, double green, double amber) =>
        value <= green ? "green" : value <= amber ? "amber" : "red";
}
