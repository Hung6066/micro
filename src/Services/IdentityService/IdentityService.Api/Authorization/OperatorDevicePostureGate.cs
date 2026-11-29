using His.Hope.IdentityService.Application.DevicePosture;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.Authorization;

/// <summary>
/// Zero Trust 2.3 device posture gate. A user "has a passing device" when at least one of
/// their enabled operator devices has a pass report that arrived within
/// <see cref="OperatorDevicePostureOptions.MaxReportAgeMinutes"/>. Console access applies the
/// rule to privileged accounts only; an approved, unexpired break-glass request for
/// <see cref="OperatorDevicePostureOptions.ExemptPermission"/> exempts the subject until it expires.
/// Warn computes the same decision and only logs it.
/// </summary>
public sealed class OperatorDevicePostureGate(
    IdentityDbContext db,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<OperatorDevicePostureGate> logger) : IOperatorDevicePostureGate
{
    public async Task<OperatorDevicePostureDecision> EvaluateConsoleAccessAsync(Guid userId, CancellationToken cancellationToken)
    {
        var options = OperatorDevicePostureOptions.From(configuration);
        if (options.Mode == OperatorDevicePostureMode.Off)
            return OperatorDevicePostureDecision.Decide(options.Mode, false, 0, false, null);

        var privileged = await new PrivilegedPasskeyPolicy(db, configuration).IsPrivilegedAsync(userId, cancellationToken);
        if (!privileged)
            return OperatorDevicePostureDecision.Decide(options.Mode, false, 0, false, null);

        var now = clock.GetUtcNow().UtcDateTime;
        var (enabled, passing) = await CountDevicesAsync(userId, options, now, cancellationToken);
        DateTime? exemptUntil = null;
        if (!passing)
            exemptUntil = await ExemptUntilAsync(userId, now, cancellationToken);

        var decision = OperatorDevicePostureDecision.Decide(options.Mode, true, enabled, passing, exemptUntil);
        // The console gateway looks access up often; log a user's outcome at most once an hour
        // (a denial in Enforce is logged every time).
        if (decision.Allowed && !ShouldLog(userId, decision.Reason, now))
            return decision;
        if (decision.Exempt)
        {
            logger.LogWarning(
                "Device posture gate: privileged user {UserId} has no passing device but is exempt by break-glass until {ExemptUntil:O} (mode {Mode}).",
                userId, decision.ExemptUntil, options.Mode);
        }
        else if (decision.WouldDeny)
        {
            logger.LogWarning(
                "Device posture gate: privileged user {UserId} has no passing device ({Reason}); console access {Outcome} (mode {Mode}).",
                userId, decision.Reason, decision.Allowed ? "allowed (not enforced)" : "denied", options.Mode);
        }
        return decision;
    }

    /// <summary>
    /// Sign-in hook: true when <c>device_posture_fresh=true</c> must be added to the session (Enforce
    /// and a passing device). In Warn the result is computed and logged; Off does nothing.
    /// </summary>
    public async Task<bool> ShouldIssueFreshPostureClaimAsync(Guid userId, CancellationToken cancellationToken)
    {
        var options = OperatorDevicePostureOptions.From(configuration);
        if (options.Mode == OperatorDevicePostureMode.Off)
            return false;
        var (_, passing) = await CountDevicesAsync(userId, options, clock.GetUtcNow().UtcDateTime, cancellationToken);
        if (options.Mode == OperatorDevicePostureMode.Warn)
        {
            logger.LogInformation(
                "Device posture at sign-in for {UserId}: passing device {Passing}; device_posture_fresh not issued (mode Warn).",
                userId, passing);
            return false;
        }
        return passing;
    }

    /// <summary>Enabled devices of the user and whether one of them has a fresh pass.</summary>
    public async Task<(int Enabled, bool Passing)> CountDevicesAsync(
        Guid userId, OperatorDevicePostureOptions options, DateTime now, CancellationToken cancellationToken)
    {
        var devices = await db.OperatorDevices.AsNoTracking()
            .TagWith("Identity.ZeroTrust.DevicePostureGate")
            .Where(device => device.OwnerUserId == userId && device.IsEnabled)
            .Select(device => new { device.PostureStatus, device.LastReportAt })
            .ToListAsync(cancellationToken);
        return (devices.Count,
            devices.Any(device => OperatorDevicePostureEvaluator.IsFreshPass(device.PostureStatus, device.LastReportAt, options, now)));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), DateTime> LastLogged = new();
    private static readonly TimeSpan LogInterval = TimeSpan.FromHours(1);

    private static bool ShouldLog(Guid userId, string reason, DateTime now)
    {
        if (reason == OperatorDevicePostureDecision.PassingDevice)
            return false;
        var key = (userId, reason);
        if (LastLogged.TryGetValue(key, out var last) && now - last < LogInterval)
            return false;
        if (LastLogged.Count > 10_000)
            LastLogged.Clear();
        LastLogged[key] = now;
        return true;
    }

    private Task<DateTime?> ExemptUntilAsync(Guid userId, DateTime now, CancellationToken cancellationToken) =>
        db.BreakGlassRequests.AsNoTracking()
            .Where(item => item.SubjectUserId == userId &&
                           item.PermissionCode == OperatorDevicePostureOptions.ExemptPermission &&
                           item.Status == "approved" &&
                           item.RevokedAt == null &&
                           item.ExpiresAt > now)
            .MaxAsync(item => (DateTime?)item.ExpiresAt, cancellationToken);
}
