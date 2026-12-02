using System.Security.Claims;
using System.Text.Json;
using His.Hope.Bff.Core.Authentication;
using His.Hope.Contracts;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Api.Services;
using His.Hope.IdentityService.Application.KnownDevices;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.Infrastructure.Audit;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Self-service known devices and "Có phải bạn không?" number matching, on the same
/// authenticated route group as <c>GET /sessions</c> (<c>/api/v1/auth</c>), plus the two
/// pending-sign-in endpoints the MFA page uses to start and poll a prompt.
/// </summary>
public static class KnownDeviceEndpoints
{
    public const string DevicesSegment = "/devices";
    public const string SignInPromptsSegment = "/sign-in-prompts";
    public const string DeviceApprovalStartSegment = "/mfa/device-approval/start";
    public const string DeviceApprovalPollSegment = "/mfa/device-approval/poll";

    public const string PromptMismatchErrorCode = "sign_in_prompt_mismatch";
    public const string PromptClosedErrorCode = "sign_in_prompt_closed";
    public const string TrustedDeviceRequiredErrorCode = "trusted_device_required";
    public const string PromptDeniedSignal = "sign-in-prompt-denied";

    public sealed record RenameKnownDeviceRequest(string? Name);
    public sealed record ApproveSignInPromptRequest(int? Number);

    public static RouteGroupBuilder MapKnownDeviceEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet(DevicesSegment, async (
            HttpContext httpContext,
            IdentityDbContext db,
            IConnectionMultiplexer redis,
            IUserSessionTracker sessionTracker,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var redisDb = redis.GetDatabase();
            var devices = await db.KnownDevices.AsNoTracking()
                .Where(device => device.UserId == userId.Value && device.RevokedAt == null)
                .OrderByDescending(device => device.LastSeenAt)
                .ToListAsync(ct);
            var currentId = await ResolveCurrentDeviceIdAsync(httpContext, redisDb, devices, userId.Value);
            var sessions = await KnownDeviceSessions.CountLiveSessionsAsync(redisDb, sessionTracker, userId.Value);

            return Results.Ok(devices.Select(device => new
            {
                id = device.Id,
                name = device.Name,
                browser = device.Browser,
                os = device.Os,
                deviceType = device.DeviceType,
                firstSeenAt = device.FirstSeenAt,
                lastSeenAt = device.LastSeenAt,
                lastIpMasked = device.LastIpMasked,
                approximateLocation = device.LastLocation,
                trusted = device.TrustedAt != null,
                isCurrent = device.Id == currentId,
                activeSessions = sessions.GetValueOrDefault(device.Id)
            }));
        })
        .RequireAuthorization()
        .WithOpenApi();

        group.MapPut(DevicesSegment + "/{id:guid}", async (
            Guid id,
            RenameKnownDeviceRequest? request,
            HttpContext httpContext,
            IdentityDbContext db,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var name = request?.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > KnownDevice.NameMaxLength || name.Any(char.IsControl))
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: $"The device name must be 1 to {KnownDevice.NameMaxLength} characters.",
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.Validation });

            var device = await db.KnownDevices.SingleOrDefaultAsync(
                item => item.Id == id && item.UserId == userId.Value && item.RevokedAt == null, ct);
            if (device is null) return Results.NotFound();

            device.Name = name;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .RequireAuthorization()
        .RequireRateLimiting("mfa")
        .RequireCookieCsrf()
        .WithOpenApi();

        group.MapPost(DevicesSegment + "/{id:guid}/sign-out", (
            Guid id, HttpContext httpContext, CancellationToken ct) =>
            SignOutDeviceAsync(httpContext, id, forget: false, ct))
        .RequireAuthorization()
        .RequireRateLimiting("mfa")
        .RequireCookieCsrf()
        .WithOpenApi();

        group.MapDelete(DevicesSegment + "/{id:guid}", (
            Guid id, HttpContext httpContext, CancellationToken ct) =>
            SignOutDeviceAsync(httpContext, id, forget: true, ct))
        .RequireAuthorization()
        .RequireRateLimiting("mfa")
        .RequireCookieCsrf()
        .WithOpenApi();

        group.MapGet(SignInPromptsSegment, async (
            HttpContext httpContext,
            IdentityDbContext db,
            IConnectionMultiplexer redis,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var redisDb = redis.GetDatabase();
            var approver = await ResolveApprovingDeviceAsync(httpContext, db, redisDb, userId.Value, ct);
            if (approver is null)
                return Results.Ok(Array.Empty<object>());

            var prompts = await DeviceApprovalPrompts.ListOpenAsync(redisDb, userId.Value);
            return Results.Ok(prompts
                .Where(prompt => !string.Equals(prompt.RequestingDeviceHash, approver.DeviceTokenHash, StringComparison.Ordinal))
                .Select(prompt => new
                {
                    id = prompt.Id,
                    createdAt = prompt.CreatedAt,
                    expiresAt = prompt.ExpiresAt,
                    browser = prompt.Browser,
                    os = prompt.Os,
                    deviceName = prompt.DeviceName,
                    approximateLocation = prompt.ApproximateLocation,
                    lastIpMasked = prompt.LastIpMasked,
                    choices = prompt.Choices
                }));
        })
        .RequireAuthorization()
        .RequireRateLimiting("auth")
        .WithOpenApi();

        group.MapPost(SignInPromptsSegment + "/{id}/approve", async (
            string id,
            ApproveSignInPromptRequest? request,
            HttpContext httpContext,
            IdentityDbContext db,
            IConnectionMultiplexer redis,
            IAuditService audit,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();
            if (request?.Number is not { } number)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.Validation });

            var redisDb = redis.GetDatabase();
            var (prompt, failure) = await LoadPromptForApproverAsync(httpContext, db, redisDb, userId.Value, id, ct);
            if (failure is not null) return failure;

            if (number != prompt!.CorrectNumber)
            {
                if (await DeviceApprovalPrompts.TryDecideAsync(redisDb, prompt, DeviceApprovalPrompts.Denied))
                    await RecordDenialAsync(httpContext, db, redisDb, audit, prompt, "number_mismatch", ct);
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDeviceApproval("mismatch");
                return Results.Json(new { errorCode = PromptMismatchErrorCode }, statusCode: StatusCodes.Status409Conflict);
            }

            if (!await DeviceApprovalPrompts.TryDecideAsync(redisDb, prompt, DeviceApprovalPrompts.Approved))
            {
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDeviceApproval("expired");
                return Results.Json(new { errorCode = PromptClosedErrorCode }, statusCode: StatusCodes.Status409Conflict);
            }

            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDeviceApproval("approved");
            await AdminAudit.LogAsync(audit, httpContext, "SIGN_IN_PROMPT_APPROVE", "SignInPrompt", prompt.Id, ct);
            return Results.Ok(new { approved = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("mfa")
        .RequireCookieCsrf()
        .WithOpenApi();

        group.MapPost(SignInPromptsSegment + "/{id}/deny", async (
            string id,
            HttpContext httpContext,
            IdentityDbContext db,
            IConnectionMultiplexer redis,
            IAuditService audit,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var redisDb = redis.GetDatabase();
            var (prompt, failure) = await LoadPromptForApproverAsync(httpContext, db, redisDb, userId.Value, id, ct);
            if (failure is not null) return failure;

            if (await DeviceApprovalPrompts.TryDecideAsync(redisDb, prompt!, DeviceApprovalPrompts.Denied))
            {
                await RecordDenialAsync(httpContext, db, redisDb, audit, prompt!, "denied_by_user", ct);
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDeviceApproval("denied");
            }
            return Results.Ok(new { denied = true });
        })
        .RequireAuthorization()
        .RequireRateLimiting("mfa")
        .RequireCookieCsrf()
        .WithOpenApi();

        // ─── Pending sign-in side (MFA page of the unfamiliar browser) ───
        group.MapPost(DeviceApprovalStartSegment, async (
            HttpContext httpContext,
            OidcLoginCompletionService completion,
            IdentityDbContext db,
            IConnectionMultiplexer redis,
            IConfiguration configuration,
            UserManager<User> userManager,
            CancellationToken ct) =>
        {
            var pending = completion.TryGetPendingMfaContext(httpContext);
            if (pending is null) return Results.Unauthorized();

            var redisDb = redis.GetDatabase();
            if (await DeviceApprovalPrompts.IsBlockedAsync(redisDb, pending.PendingId))
                return His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.CountDeviceApproval("blocked", Results.Problem(statusCode: StatusCodes.Status429TooManyRequests,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = "device_approval_blocked" }));
            if (!await completion.IsDeviceApprovalAvailableAsync(httpContext, pending, ct))
                return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = "device_approval_unavailable" });

            var user = await userManager.FindByIdAsync(pending.UserId.ToString());
            var info = KnownDeviceRegistry.Describe(httpContext, configuration);
            var numbers = SignInNumberMatch.Generate();
            var now = DateTimeOffset.UtcNow;
            var prompt = new DeviceApprovalPrompt(
                DeviceApprovalPrompts.NewId(),
                pending.UserId,
                pending.PendingId,
                pending.SessionId,
                KnownDeviceRegistry.ReadTokenHash(httpContext),
                numbers.CorrectNumber,
                [.. numbers.Choices],
                now,
                now.Add(DeviceApprovalPrompts.Lifetime),
                info.Agent.Browser,
                info.Agent.Os,
                UserAgentParser.DefaultName(info.Agent, user?.PreferredLanguage),
                info.Location,
                info.MaskedIp);
            await DeviceApprovalPrompts.SaveAsync(redisDb, prompt);
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordDeviceApproval("started");

            try
            {
                await NewDeviceSignInNotifier.EnqueueApprovalPushAsync(db, pending.UserId, prompt.DeviceName, prompt.ApproximateLocation, prompt.Id, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                httpContext.RequestServices.GetService<ILogger<KnownDeviceRegistry>>()?
                    .LogWarning(exception, "Sign-in approval push could not be queued for {UserId}.", pending.UserId);
            }

            return Results.Ok(new
            {
                promptId = prompt.Id,
                number = prompt.CorrectNumber,
                expiresInMs = (int)DeviceApprovalPrompts.Lifetime.TotalMilliseconds
            });
        })
        .AllowAnonymous()
        .RequireRateLimiting("mfa")
        .WithOpenApi();

        group.MapGet(DeviceApprovalPollSegment, async (
            string promptId,
            HttpContext httpContext,
            OidcLoginCompletionService completion,
            IConnectionMultiplexer redis,
            CancellationToken ct) =>
        {
            var pending = completion.TryGetPendingMfaContext(httpContext);
            if (pending is null) return Results.Unauthorized();

            var redisDb = redis.GetDatabase();
            var prompt = await DeviceApprovalPrompts.GetAsync(redisDb, promptId);
            if (prompt is null)
                return His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.CountDeviceApproval("expired", Results.Problem(statusCode: StatusCodes.Status410Gone,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = "device_approval_expired" }));
            if (prompt.UserId != pending.UserId ||
                !string.Equals(prompt.PendingId, pending.PendingId, StringComparison.Ordinal) ||
                !string.Equals(prompt.SessionId, pending.SessionId, StringComparison.Ordinal))
                return Results.Unauthorized();

            var decision = await DeviceApprovalPrompts.GetDecisionAsync(redisDb, prompt.Id);
            if (decision is null)
                return Results.Accepted(value: new { status = "pending" });

            await DeviceApprovalPrompts.DeleteAsync(redisDb, prompt);
            if (decision != DeviceApprovalPrompts.Approved)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = "device_approval_denied" });

            var redirectUrl = await completion.CompleteMfaWithDeviceApprovalAsync(httpContext, prompt.UserId, ct);
            return redirectUrl is null
                ? Results.Unauthorized()
                : Results.Ok(new { status = "approved", redirectUrl });
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth")
        .WithOpenApi();

        return group;
    }

    /// <summary>Read-only known devices of a user for administrators (<c>/api/v1/admin/users/{userId}/known-devices</c>).</summary>
    public static RouteGroupBuilder MapAdminKnownDeviceEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/users/{userId:guid}/known-devices", async (
            Guid userId,
            HttpContext httpContext,
            IdentityDbContext db,
            CancellationToken ct) =>
        {
            var tenantFilter = His.Hope.IdentityService.Api.Authorization.IamTenantHttpContext.RequireFilter(httpContext);
            if (await His.Hope.IdentityService.Api.Authorization.IamTenantAccessGuard.EnsureUserAccessAsync(db, userId, tenantFilter, ct) is { } accessError)
                return accessError;
            if (!await db.Users.AsNoTracking().AnyAsync(user => user.Id == userId, ct))
                return Results.NotFound();

            var devices = await db.KnownDevices.AsNoTracking()
                .Where(device => device.UserId == userId)
                .OrderByDescending(device => device.LastSeenAt)
                .Select(device => new
                {
                    id = device.Id,
                    name = device.Name,
                    browser = device.Browser,
                    os = device.Os,
                    deviceType = device.DeviceType,
                    firstSeenAt = device.FirstSeenAt,
                    lastSeenAt = device.LastSeenAt,
                    lastIpMasked = device.LastIpMasked,
                    approximateLocation = device.LastLocation,
                    trusted = device.TrustedAt != null && device.RevokedAt == null,
                    trustedAt = device.TrustedAt,
                    revokedAt = device.RevokedAt
                })
                .ToListAsync(ct);
            return Results.Ok(devices);
        })
        .RequireAuthorization(His.Hope.SharedKernel.Authorization.AuthorizationPolicyNames.Permissions.AdminUsersRead)
        .WithTenantReadScope(His.Hope.SharedKernel.Authorization.HisHopePermissions.Admin.UsersRead)
        .WithOpenApi();
        return admin;
    }

    /// <summary>Sign-out (forget = false) or forget (true) of one known device.</summary>
    private static async Task<IResult> SignOutDeviceAsync(HttpContext httpContext, Guid id, bool forget, CancellationToken ct)
    {
        var userId = GetUserId(httpContext);
        if (userId is null) return Results.Unauthorized();

        var services = httpContext.RequestServices;
        var db = services.GetRequiredService<IdentityDbContext>();
        var redisDb = services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var configuration = services.GetRequiredService<IConfiguration>();
        var device = await db.KnownDevices.SingleOrDefaultAsync(
            item => item.Id == id && item.UserId == userId.Value && item.RevokedAt == null, ct);
        if (device is null) return Results.NotFound();

        var currentId = await ResolveCurrentDeviceIdAsync(httpContext, redisDb, [device], userId.Value);
        await KnownDeviceSessions.SignOutDeviceAsync(
            redisDb,
            services.GetRequiredService<IUserSessionTracker>(),
            services.GetService<RedisRefreshTokenStore>(),
            services.GetService<SessionTokenProtector>(),
            userId.Value,
            device.Id,
            ct,
            services.GetService<His.Hope.Infrastructure.Security.ITokenBlacklistService>());
        var now = DateTime.UtcNow;
        device.TrustedAt = null;
        // Refresh tokens and codes of sign-ins at or before now are refused at /connect/token.
        device.SignedOutAt = now;
        if (forget)
            device.RevokedAt = now;
        // Push tokens registered from this device's sessions stop receiving notifications.
        var userKey = userId.Value.ToString();
        foreach (var registration in await db.MobileDeviceRegistrations
                     .Where(item => item.UserId == userKey && item.KnownDeviceId == device.Id && item.RevokedAt == null)
                     .ToListAsync(ct))
            registration.RevokedAt = now;
        await db.SaveChangesAsync(ct);
        // The next sign-in from this device is announced again.
        await redisDb.KeyDeleteAsync(NewDeviceSignInNotifier.NotifiedKey(device.Id));

        if (currentId == device.Id)
        {
            var domain = BffHelpers.CookieDomain(configuration);
            httpContext.Response.Cookies.Delete(HisHopeProtocolConstants.Cookies.BrowserSession, new CookieOptions { Domain = domain, Path = "/" });
            httpContext.Response.Cookies.Delete(HisHopeProtocolConstants.Cookies.BrowserCsrf, new CookieOptions { Domain = domain, Path = "/" });
            if (forget)
                httpContext.Response.Cookies.Delete(KnownDeviceRegistry.CookieName, new CookieOptions { Domain = domain, Path = "/" });
            await httpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        }

        His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordKnownDevice(forget ? "forgotten" : "signed_out");
        await AdminAudit.LogAsync(
            services.GetRequiredService<IAuditService>(), httpContext,
            forget ? "KNOWN_DEVICE_FORGET" : "KNOWN_DEVICE_SIGN_OUT", "KnownDevice", device.Id.ToString(), ct);
        return Results.NoContent();
    }

    private static async Task<Guid?> ResolveCurrentDeviceIdAsync(
        HttpContext httpContext, IDatabase redisDb, IReadOnlyCollection<KnownDevice> devices, Guid userId)
    {
        if (await KnownDeviceSessions.ResolveSessionDeviceIdAsync(httpContext, redisDb, userId) is { } sessionDevice)
            return sessionDevice;
        var hash = KnownDeviceRegistry.ReadTokenHash(httpContext);
        return hash is null
            ? null
            : devices.FirstOrDefault(device => string.Equals(device.DeviceTokenHash, hash, StringComparison.Ordinal))?.Id;
    }

    /// <summary>
    /// The caller's device when it may answer prompts: bound to the caller's session,
    /// trusted, not revoked and owned by the same user.
    /// </summary>
    private static async Task<KnownDevice?> ResolveApprovingDeviceAsync(
        HttpContext httpContext, IdentityDbContext db, IDatabase redisDb, Guid userId, CancellationToken ct)
    {
        if (await KnownDeviceSessions.ResolveSessionDeviceIdAsync(httpContext, redisDb, userId) is not { } deviceId)
            return null;
        return await db.KnownDevices.AsNoTracking().SingleOrDefaultAsync(
            device => device.Id == deviceId && device.UserId == userId && device.TrustedAt != null && device.RevokedAt == null, ct);
    }

    private static async Task<(DeviceApprovalPrompt? Prompt, IResult? Failure)> LoadPromptForApproverAsync(
        HttpContext httpContext, IdentityDbContext db, IDatabase redisDb, Guid userId, string id, CancellationToken ct)
    {
        var prompt = await DeviceApprovalPrompts.GetAsync(redisDb, id);
        if (prompt is null || prompt.UserId != userId)
            return (null, Results.NotFound());

        var approver = await ResolveApprovingDeviceAsync(httpContext, db, redisDb, userId, ct);
        // The device that is signing in can never approve itself.
        if (approver is null || string.Equals(prompt.RequestingDeviceHash, approver.DeviceTokenHash, StringComparison.Ordinal))
            return (null, Results.Json(new { errorCode = TrustedDeviceRequiredErrorCode }, statusCode: StatusCodes.Status403Forbidden));

        if (await DeviceApprovalPrompts.GetDecisionAsync(redisDb, prompt.Id) is not null)
            return (null, Results.Json(new { errorCode = PromptClosedErrorCode }, statusCode: StatusCodes.Status409Conflict));
        return (prompt, null);
    }

    private static async Task RecordDenialAsync(
        HttpContext httpContext, IdentityDbContext db, IDatabase redisDb, IAuditService audit,
        DeviceApprovalPrompt prompt, string reason, CancellationToken ct)
    {
        await DeviceApprovalPrompts.RecordDenialAsync(redisDb, prompt.PendingId);
        db.SecuritySignalOutbox.Add(new SecuritySignalOutbox
        {
            EventType = PromptDeniedSignal,
            Subject = prompt.UserId.ToString(),
            PayloadJson = JsonSerializer.Serialize(new
            {
                eventType = PromptDeniedSignal,
                subject = prompt.UserId.ToString(),
                severity = "warning",
                reason,
                requestingDevice = prompt.DeviceName,
                approximateLocation = prompt.ApproximateLocation,
                lastIpMasked = prompt.LastIpMasked,
                occurredAt = DateTime.UtcNow
            })
        });
        await db.SaveChangesAsync(ct);
        await AdminAudit.LogAsync(audit, httpContext, "SIGN_IN_PROMPT_DENY", "SignInPrompt", prompt.Id, ct);
    }

    private static Guid? GetUserId(HttpContext httpContext)
    {
        var claim = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)
                    ?? httpContext.User.FindFirst(HisHopeProtocolConstants.Claims.Subject);
        return claim is not null && Guid.TryParse(claim.Value, out var id) ? id : null;
    }
}
