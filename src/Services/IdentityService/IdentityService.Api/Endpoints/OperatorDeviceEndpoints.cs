using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.DevicePosture;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Zero Trust 2.3: operator device inventory and signed posture reports.
/// <list type="bullet">
/// <item>A signed-in user enrols their own device (fresh MFA) and lists their devices.</item>
/// <item>The device agent posts signed reports; the endpoint is anonymous at the HTTP layer and
/// authenticated by the ECDSA P-256 signature over the canonical report string
/// (docs/security/device-posture-report-format.md).</item>
/// <item>Super admins list every device and disable / re-enable devices.</item>
/// </list>
/// </summary>
public static class OperatorDeviceEndpoints
{
    public const string UserDevicesRoute = IdentityApiRoutes.DevicePosture + "/devices";
    public const string ReportsRoute = IdentityApiRoutes.DevicePosture + "/reports";
    public const string AdminDevicesSegment = "/zero-trust/devices";
    public const string ResourceType = "OperatorDevice";
    public const int MaxDevicesPerUser = 10;
    private const string NonceKeyPrefix = "identity:device-posture:nonce:";
    private const string RejectedErrorCode = "device_report_rejected";
    private static readonly Regex NamePattern = new(@"^[A-Za-z0-9][A-Za-z0-9 ._-]{0,63}\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public sealed record EnrollOperatorDeviceRequest(string? Name, string? Platform, string? PublicKey);

    /// <summary>The body of a posture report; the signature travels in the X-Device-Signature header.</summary>
    public sealed record OperatorDevicePostureReportRequest(
        Guid DeviceId, string? Timestamp, string? Nonce, string? OsVersion, string? LastPatchDate,
        bool? DiskEncryption, bool? ScreenLock, bool? Firewall);

    public sealed record OperatorDeviceDto(
        Guid Id, Guid OwnerUserId, string? OwnerEmail, string Name, string Platform, string Fingerprint,
        DateTime EnrolledAt, bool IsEnabled, DateTime? DisabledAt, DateTime? LastReportAt,
        string? PostureStatus, IReadOnlyList<string> PostureReasons, bool FreshPass,
        string? OsVersion, DateOnly? LastPatchDate, bool? DiskEncryption, bool? ScreenLock, bool? Firewall);

    public sealed record OperatorDevicePostureReportResponse(
        Guid DeviceId, string Status, IReadOnlyList<string> Reasons, bool FreshPass, DateTime ReceivedAt);

    /// <summary>User routes (enrol, list mine) and the signed report route.</summary>
    public static void MapOperatorDeviceEndpoints(this WebApplication app)
    {
        var mine = app.MapGroup(UserDevicesRoute).RequireAuthorization();
        mine.MapGet("", ListMine);
        mine.MapPost("", Enroll);

        app.MapPost(ReportsRoute, SubmitReport)
            .AllowAnonymous()
            .RequireRateLimiting("webhook")
            .WithOpenApi();
    }

    /// <summary>Maps on the super-admin /api/v1/admin/iam group.</summary>
    public static void MapOperatorDeviceAdminEndpoints(this RouteGroupBuilder iam)
    {
        var devices = iam.MapGroup(AdminDevicesSegment);
        devices.MapGet("", ListAll);
        devices.MapPost("/{id:guid}/disable", (Guid id, HttpContext http, IdentityDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct) =>
            SetEnabledAsync(id, false, http, db, configuration, clock, ct));
        devices.MapPost("/{id:guid}/enable", (Guid id, HttpContext http, IdentityDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct) =>
            SetEnabledAsync(id, true, http, db, configuration, clock, ct));
    }

    internal static async Task<IResult> ListMine(
        HttpContext http, IdentityDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        if (CurrentUserId(http.User) is not { } me)
            return Results.Forbid();
        var options = OperatorDevicePostureOptions.From(configuration);
        var now = clock.GetUtcNow().UtcDateTime;
        var devices = await db.OperatorDevices.AsNoTracking()
            .Where(device => device.OwnerUserId == me)
            .OrderByDescending(device => device.IsEnabled).ThenBy(device => device.Name)
            .ToListAsync(ct);
        return Results.Ok(new
        {
            mode = options.Mode.ToString(),
            maxReportAgeMinutes = options.MaxReportAgeMinutes,
            items = devices.Select(device => ToDto(device, null, options, now)).ToArray()
        });
    }

    internal static async Task<IResult> Enroll(
        EnrollOperatorDeviceRequest request, HttpContext http, IdentityDbContext db, IConfiguration configuration,
        TimeProvider clock, CancellationToken ct)
    {
        if (StepUpAuthenticationGuard.RequireFreshMfa(http) is { } stepUp)
            return stepUp;
        if (CurrentUserId(http.User) is not { } owner)
            return Results.Forbid();

        var name = request.Name?.Trim() ?? string.Empty;
        var platform = request.Platform?.Trim().ToLowerInvariant() ?? string.Empty;
        var errors = new Dictionary<string, string[]>();
        if (!NamePattern.IsMatch(name))
            errors["name"] = ["Use 1-64 letters, digits, spaces, '.', '_' or '-' (starting with a letter or digit)."];
        if (!OperatorDevice.Platforms.Contains(platform))
            errors["platform"] = ["Platform must be windows, macos or linux."];
        if (!OperatorDevicePostureReportFormat.TryNormalizePublicKey(request.PublicKey, out var publicKey, out var fingerprint))
            errors["publicKey"] = ["Paste an ECDSA P-256 public key: a PEM 'PUBLIC KEY' block or base64 DER SubjectPublicKeyInfo."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (await db.OperatorDevices.CountAsync(device => device.OwnerUserId == owner, ct) >= MaxDevicesPerUser)
            return Problem(StatusCodes.Status409Conflict, "operator_device_limit", $"At most {MaxDevicesPerUser} devices can be enrolled per user.");
        if (await db.OperatorDevices.AnyAsync(device => device.Fingerprint == fingerprint, ct))
            return Problem(StatusCodes.Status409Conflict, "operator_device_key_in_use", "This public key is already enrolled.");
        if (await db.OperatorDevices.AnyAsync(device => device.OwnerUserId == owner && device.Name == name, ct))
            return Problem(StatusCodes.Status409Conflict, "operator_device_exists", $"You already have a device named '{name}'.");

        var now = clock.GetUtcNow().UtcDateTime;
        var device = new OperatorDevice
        {
            Id = Guid.NewGuid(), OwnerUserId = owner, Name = name, Platform = platform,
            PublicKey = publicKey, Fingerprint = fingerprint, EnrolledAt = now, EnrolledBy = owner, IsEnabled = true,
        };
        db.OperatorDevices.Add(device);
        await db.SaveChangesAsync(ct);
        await AdminAudit.LogAuthorizationChangeAsync(db, http, "OPERATOR_DEVICE_ENROLL", ResourceType, device.Id.ToString("D"),
            $"Operator device '{name}' ({platform}) enrolled.", null, Snapshot(device), ct);
        var options = OperatorDevicePostureOptions.From(configuration);
        return Results.Created($"{UserDevicesRoute}/{device.Id:D}", ToDto(device, null, options, now));
    }

    internal static async Task<IResult> ListAll(
        IdentityDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        var options = OperatorDevicePostureOptions.From(configuration);
        var now = clock.GetUtcNow().UtcDateTime;
        var devices = await db.OperatorDevices.AsNoTracking()
            .OrderByDescending(device => device.IsEnabled).ThenBy(device => device.OwnerUserId).ThenBy(device => device.Name)
            .Take(500)
            .ToListAsync(ct);
        var emails = await OwnerEmailsAsync(db, devices, ct);
        return Results.Ok(new
        {
            mode = options.Mode.ToString(),
            maxReportAgeMinutes = options.MaxReportAgeMinutes,
            items = devices.Select(device => ToDto(device, emails.GetValueOrDefault(device.OwnerUserId), options, now)).ToArray()
        });
    }

    private static async Task<IResult> SetEnabledAsync(
        Guid id, bool enabled, HttpContext http, IdentityDbContext db, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        if (StepUpAuthenticationGuard.RequireFreshMfa(http) is { } stepUp)
            return stepUp;
        if (CurrentUserId(http.User) is not { } actor)
            return Results.Forbid();
        var device = await db.OperatorDevices.FirstOrDefaultAsync(item => item.Id == id, ct);
        if (device is null)
            return Problem(StatusCodes.Status404NotFound, "operator_device_not_found", "The operator device does not exist.");
        var options = OperatorDevicePostureOptions.From(configuration);
        var now = clock.GetUtcNow().UtcDateTime;
        if (device.IsEnabled == enabled)
            return Results.Ok(ToDto(device, null, options, now));

        var before = Snapshot(device);
        device.IsEnabled = enabled;
        device.DisabledAt = enabled ? null : now;
        device.DisabledBy = enabled ? null : actor;
        await db.SaveChangesAsync(ct);
        await AdminAudit.LogAuthorizationChangeAsync(db, http, enabled ? "OPERATOR_DEVICE_ENABLE" : "OPERATOR_DEVICE_DISABLE",
            ResourceType, id.ToString("D"),
            enabled
                ? $"Operator device '{device.Name}' re-enabled."
                : $"Operator device '{device.Name}' disabled; its posture reports are refused and it no longer counts as a passing device.",
            before, Snapshot(device), ct);
        return Results.Ok(ToDto(device, null, options, now));
    }

    /// <remarks>
    /// Order of checks: shape (400), device known and enabled, timestamp within ±5 minutes,
    /// signature, then nonce (remembered in Redis only after the signature verified, so an
    /// unauthenticated caller cannot burn nonces). Every authentication failure answers the same
    /// 401 and changes nothing stored.
    /// </remarks>
    internal static async Task<IResult> SubmitReport(
        OperatorDevicePostureReportRequest request, HttpContext http, IdentityDbContext db,
        IConnectionMultiplexer redis, IConfiguration configuration, TimeProvider clock,
        ILoggerFactory loggers, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var logger = loggers.CreateLogger(typeof(OperatorDeviceEndpoints));

        var errors = new Dictionary<string, string[]>();
        if (request.DeviceId == Guid.Empty)
            errors["deviceId"] = ["deviceId is required."];
        if (!OperatorDevicePostureReportFormat.TryParseTimestamp(request.Timestamp, out var reportedAt))
            errors["timestamp"] = [$"Use UTC '{OperatorDevicePostureReportFormat.TimestampFormat}'."];
        if (!OperatorDevicePostureReportFormat.IsValidNonce(request.Nonce))
            errors["nonce"] = ["Use 16-128 characters of A-Z, a-z, 0-9, '-' or '_'."];
        if (!OperatorDevicePostureReportFormat.IsValidOsVersion(request.OsVersion))
            errors["osVersion"] = ["Use 1-64 characters of letters, digits, spaces and . _ + ( ) / -."];
        if (!OperatorDevicePostureReportFormat.TryParsePatchDate(request.LastPatchDate, out var lastPatchDate))
            errors["lastPatchDate"] = [$"Use '{OperatorDevicePostureReportFormat.PatchDateFormat}'."];
        if (request.DiskEncryption is null)
            errors["diskEncryption"] = ["diskEncryption is required."];
        if (request.ScreenLock is null)
            errors["screenLock"] = ["screenLock is required."];
        if (request.Firewall is null)
            errors["firewall"] = ["firewall is required."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var signature = http.Request.Headers[OperatorDevicePostureReportFormat.SignatureHeader].FirstOrDefault();
        var device = await db.OperatorDevices.FirstOrDefaultAsync(item => item.Id == request.DeviceId, ct);
        if (device is null || !device.IsEnabled)
            return Rejected(logger, request.DeviceId, device is null ? "unknown_device" : "disabled_device");

        var now = clock.GetUtcNow().UtcDateTime;
        if ((reportedAt - now).Duration() > OperatorDevicePostureReportFormat.ClockSkew)
            return Rejected(logger, request.DeviceId, "timestamp_outside_window");

        var canonical = OperatorDevicePostureReportFormat.Canonical(
            device.Id, request.Timestamp!, request.Nonce!, request.OsVersion!, request.LastPatchDate!,
            request.DiskEncryption!.Value, request.ScreenLock!.Value, request.Firewall!.Value);
        if (!OperatorDevicePostureReportFormat.Verify(device.PublicKey, canonical, signature))
            return Rejected(logger, request.DeviceId, "bad_signature");

        // The window is ±5 minutes, so a nonce older than 10 minutes can no longer pass the
        // timestamp check and does not need to be remembered longer.
        var nonceKey = $"{NonceKeyPrefix}{device.Id:N}:{request.Nonce}";
        if (!await redis.GetDatabase().StringSetAsync(nonceKey, "1",
                OperatorDevicePostureReportFormat.ClockSkew * 2, When.NotExists))
            return Rejected(logger, request.DeviceId, "replayed_nonce");

        var options = OperatorDevicePostureOptions.From(configuration);
        var signals = new OperatorDevicePostureSignals(
            request.OsVersion!, lastPatchDate, request.DiskEncryption.Value, request.ScreenLock.Value, request.Firewall.Value);
        var evaluation = OperatorDevicePostureEvaluator.Evaluate(device.Platform, signals, options, now);
        var reasonsJson = JsonSerializer.Serialize(evaluation.Reasons);

        device.LastReportAt = now;
        device.LastReportTimestamp = reportedAt;
        device.OsVersion = signals.OsVersion;
        device.LastPatchDate = signals.LastPatchDate;
        device.DiskEncryption = signals.DiskEncryption;
        device.ScreenLock = signals.ScreenLock;
        device.Firewall = signals.Firewall;
        device.PostureStatus = evaluation.Status;
        device.PostureReasons = reasonsJson;
        db.OperatorDevicePostureReports.Add(new OperatorDevicePostureReport
        {
            Id = Guid.NewGuid(), DeviceId = device.Id, ReceivedAt = now, ReportTimestamp = reportedAt,
            OsVersion = signals.OsVersion, LastPatchDate = signals.LastPatchDate, DiskEncryption = signals.DiskEncryption,
            ScreenLock = signals.ScreenLock, Firewall = signals.Firewall, Status = evaluation.Status, Reasons = reasonsJson,
        });
        await db.SaveChangesAsync(ct);

        // Bounded history: keep the newest HistoryLimit reports of this device.
        var deviceId = device.Id;
        var surplus = db.OperatorDevicePostureReports
            .Where(item => item.DeviceId == deviceId)
            .OrderByDescending(item => item.ReceivedAt).ThenByDescending(item => item.Id)
            .Skip(options.HistoryLimit)
            .Select(item => item.Id);
        await db.OperatorDevicePostureReports.Where(item => surplus.Contains(item.Id)).ExecuteDeleteAsync(ct);

        if (evaluation.Status != OperatorDevicePostureEvaluator.Pass)
        {
            logger.LogInformation("Operator device {DeviceId} reported posture {Status}: {Reasons}.",
                device.Id, evaluation.Status, string.Join(",", evaluation.Reasons));
        }
        return Results.Ok(new OperatorDevicePostureReportResponse(
            device.Id, evaluation.Status, evaluation.Reasons,
            OperatorDevicePostureEvaluator.IsFreshPass(evaluation.Status, now, options, now),
            DateTime.SpecifyKind(now, DateTimeKind.Utc)));
    }

    internal static async Task<Dictionary<Guid, string?>> OwnerEmailsAsync(
        IdentityDbContext db, IReadOnlyCollection<OperatorDevice> devices, CancellationToken ct)
    {
        var ownerIds = devices.Select(device => device.OwnerUserId).Distinct().ToArray();
        if (ownerIds.Length == 0)
            return [];
        return await db.Users.AsNoTracking().Where(user => ownerIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Email ?? user.UserName, ct);
    }

    internal static OperatorDeviceDto ToDto(OperatorDevice device, string? ownerEmail, OperatorDevicePostureOptions options, DateTime now) => new(
        device.Id, device.OwnerUserId, ownerEmail, device.Name, device.Platform, device.Fingerprint,
        DateTime.SpecifyKind(device.EnrolledAt, DateTimeKind.Utc), device.IsEnabled, Utc(device.DisabledAt), Utc(device.LastReportAt),
        device.PostureStatus, ParseReasons(device.PostureReasons),
        device.IsEnabled && OperatorDevicePostureEvaluator.IsFreshPass(device.PostureStatus, device.LastReportAt, options, now),
        device.OsVersion, device.LastPatchDate, device.DiskEncryption, device.ScreenLock, device.Firewall);

    private static IReadOnlyList<string> ParseReasons(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<string[]>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static IResult Rejected(ILogger logger, Guid deviceId, string reason)
    {
        // The reason is logged for operators; the caller always gets the same answer.
        logger.LogWarning("Operator device posture report for {DeviceId} rejected: {Reason}.", deviceId, reason);
        return Problem(StatusCodes.Status401Unauthorized, RejectedErrorCode, "The posture report was rejected.");
    }

    private static Guid? CurrentUserId(ClaimsPrincipal user)
    {
        var value = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue(HisHopeProtocolConstants.Claims.Subject);
        return Guid.TryParse(value, out var id) ? id : null;
    }

    private static DateTime? Utc(DateTime? value) => value is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;

    /// <summary>Audit snapshot: inventory fields only (the public key is identified by its fingerprint).</summary>
    private static string Snapshot(OperatorDevice item) => JsonSerializer.Serialize(new
    {
        item.Id, item.OwnerUserId, item.Name, item.Platform, item.Fingerprint, item.EnrolledAt, item.EnrolledBy,
        item.IsEnabled, item.DisabledAt, item.DisabledBy,
    });

    private static IResult Problem(int status, string code, string detail) =>
        Results.Problem(statusCode: status, detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = code });
}
