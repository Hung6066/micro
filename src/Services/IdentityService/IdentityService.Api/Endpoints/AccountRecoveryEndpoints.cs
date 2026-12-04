using System.Security.Claims;
using System.Text.Json;
using His.Hope.Contracts;
using His.Hope.Bff.Core.Authentication;
using His.Hope.IdentityService.Application.DTOs;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using His.Hope.Contracts.Identity;
using His.Hope.SharedKernel.Protocol;
using His.Hope.IdentityService.Api.KnownDevices;

namespace His.Hope.IdentityService.Api.Endpoints;

public static class AccountRecoveryEndpoints
{
    public static RouteGroupBuilder MapAccountRecoveryEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost(IdentityApiRoutes.ForgotPasswordSegment, async (
            ForgotPasswordRequest request,
            IIdentityService identityService,
            UserManager<User> userManager,
            IConnectionMultiplexer redis,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email))
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.Validation });

            try
            {
                var token = await identityService.GeneratePasswordResetTokenAsync(request.Email, ct);
                // Through the durable outbox: a provider outage neither fails this request
                // (which would reveal that the address exists) nor loses the e-mail.
                var userId = (await userManager.FindByEmailAsync(request.Email))?.Id ?? Guid.Empty;
                await His.Hope.IdentityService.Api.KnownDevices.IdentityEmailOutbox.EnqueueAsync(redis.GetDatabase(),
                    new His.Hope.IdentityService.Api.KnownDevices.IdentityEmailMessage(
                        request.Email, "Password Reset — Nacoms", $"Your password reset token: {token}",
                        "password_reset", userId, DateTimeOffset.UtcNow));
                logger.LogInformation("Password reset email queued.");
            }
            catch (KeyNotFoundException)
            {
                // Don't reveal whether email exists
            }

            return Results.Ok(new { message = "If the email exists, a reset link has been sent." });
        })
        .RequireRateLimiting("auth")
        .AllowAnonymous()
        .WithOpenApi();

        group.MapPost(IdentityApiRoutes.ResetPasswordSegment, async (
            ResetPasswordRequest request,
            IIdentityService identityService,
            UserManager<User> userManager,
            His.Hope.Infrastructure.Security.ITokenBlacklistService tokenBlacklist,
            His.Hope.IdentityService.Application.OpenIddict.IOpenIddictSubjectRevoker subjectRevoker,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) ||
                string.IsNullOrWhiteSpace(request.Token) ||
                string.IsNullOrWhiteSpace(request.NewPassword))
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.PasswordResetFieldsRequired });

            try
            {
                await identityService.ResetPasswordAsync(request.Email, request.Token, request.NewPassword, ct);
                // A reset is the recovery path after a suspected compromise: end
                // every existing session, access token and OIDC grant.
                if (await userManager.FindByEmailAsync(request.Email) is { } resetUser)
                {
                    // The reset token only reached the address by e-mail, so using it proves the
                    // address: an invited buyer account becomes able to sign in (confirmed e-mail
                    // is required in production).
                    if (!resetUser.EmailConfirmed)
                    {
                        resetUser.EmailConfirmed = true;
                        await userManager.UpdateAsync(resetUser);
                    }
                    await tokenBlacklist.RevokeAllUserTokensAsync(resetUser.Id.ToString(), ct);
                    await subjectRevoker.RevokeAllAsync(resetUser.Id, ct);
                }
                logger.LogInformation("Password reset completed.");
                return Results.Ok(new { message = "Password has been reset successfully." });
            }
            catch (KeyNotFoundException)
            {
                return Results.Problem(statusCode: 400,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidPasswordResetRequest });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(statusCode: 400, detail: ex.Message,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.PasswordResetRejected });
            }
        })
        .RequireRateLimiting("auth")
        .AllowAnonymous()
        .WithOpenApi();

        group.MapPost("/change-password", async (
            ChangePasswordRequest request,
            HttpContext httpContext,
            IIdentityService identityService,
            His.Hope.Infrastructure.Security.ITokenBlacklistService tokenBlacklist,
            His.Hope.IdentityService.Application.OpenIddict.IOpenIddictSubjectRevoker subjectRevoker,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            if (string.IsNullOrWhiteSpace(request.CurrentPassword) ||
                string.IsNullOrWhiteSpace(request.NewPassword))
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.PasswordFieldsRequired });

            if (request.CurrentPassword == request.NewPassword)
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.PasswordMustChange });

            try
            {
                await identityService.ChangePasswordAsync(userId.Value, request.CurrentPassword, request.NewPassword, ct);
                await tokenBlacklist.RevokeAllUserTokensAsync(userId.Value.ToString(), ct);
                await subjectRevoker.RevokeAllAsync(userId.Value, ct);
                logger.LogInformation("Password changed for UserId={UserId}", userId);
                return Results.Ok(new { message = "Password changed successfully." });
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Problem(statusCode: 400, detail: ex.Message,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.PasswordChangeRejected });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(statusCode: 400, detail: ex.Message,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.PasswordChangeRejected });
            }
        })
        .RequireAuthorization()
        .RequireRateLimiting("mfa")
        .WithOpenApi();

        group.MapPost("/send-email-verification", async (
            HttpContext httpContext,
            IIdentityService identityService,
            IConnectionMultiplexer redis,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            try
            {
                var token = await identityService.GenerateEmailConfirmationTokenAsync(userId.Value, ct);
                var email = httpContext.User.FindFirst(ClaimTypes.Email)?.Value;
                if (!string.IsNullOrEmpty(email))
                {
                    await His.Hope.IdentityService.Api.KnownDevices.IdentityEmailOutbox.EnqueueAsync(redis.GetDatabase(),
                        new His.Hope.IdentityService.Api.KnownDevices.IdentityEmailMessage(
                            email, "Verify Your Email — Nacoms", $"Your email verification token: {token}",
                            "email_verification", userId.Value, DateTimeOffset.UtcNow));
                    logger.LogInformation("Verification email queued.");
                }
                return Results.Ok(new { message = "Verification email sent." });
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        })
        .RequireAuthorization()
        .WithOpenApi();

        group.MapPost("/verify-email", async (
            VerifyEmailRequest request,
            IIdentityService identityService,
            ILogger<Program> logger,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Token))
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.EmailVerificationFieldsRequired });

            try
            {
                await identityService.ConfirmEmailAsync(request.Email, request.Token, ct);
                logger.LogInformation("Email verification completed.");
                return Results.Ok(new { message = "Email verified successfully." });
            }
            catch (KeyNotFoundException)
            {
                return Results.Problem(statusCode: 400, extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.InvalidEmailVerificationRequest });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(statusCode: 400, detail: ex.Message,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.EmailVerificationRejected });
            }
        })
        .AllowAnonymous()
        .WithOpenApi();

        group.MapGet("/sessions", async (
            HttpContext httpContext,
            IUserSessionTracker sessionTracker,
            IConnectionMultiplexer redis,
            His.Hope.IdentityService.Infrastructure.Persistence.IdentityDbContext dbContext,
            CancellationToken ct) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var userKey = userId.Value.ToString();
            var currentSessionId = httpContext.Request.Cookies[HisHopeProtocolConstants.Cookies.BrowserSession];
            var sessionIds = await sessionTracker.GetUserSessionsAsync(userKey);
            var db = redis.GetDatabase();
            var live = new List<(string Id, SessionData Data)>();

            // The tracker set outlives the session keys (they expire on their own), so ids whose
            // session is gone or expired are dropped from the set instead of being listed.
            foreach (var sid in sessionIds)
            {
                var data = await db.StringGetAsync($"session:{sid}");
                SessionData? session = null;
                if (data.HasValue)
                {
                    try { session = JsonSerializer.Deserialize<SessionData>((string)data!); }
                    catch (JsonException) { session = null; }
                }
                if (session is null || session.IsExpired || !string.Equals(session.UserId, userKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (session is null || session.IsExpired)
                        await sessionTracker.RemoveSessionAsync(userKey, sid);
                    continue;
                }
                live.Add((sid, session));
            }

            var deviceIds = live.Where(item => item.Data.KnownDeviceId is not null)
                .Select(item => item.Data.KnownDeviceId!.Value).Distinct().ToList();
            var devices = deviceIds.Count == 0
                ? new Dictionary<Guid, KnownDevice>()
                : await dbContext.KnownDevices.AsNoTracking()
                    .Where(device => device.UserId == userId.Value && deviceIds.Contains(device.Id))
                    .ToDictionaryAsync(device => device.Id, ct);

            var sessions = live
                .Select(item =>
                {
                    KnownDevice? device = null;
                    if (item.Data.KnownDeviceId is { } deviceId)
                        devices.TryGetValue(deviceId, out device);
                    return new SessionInfo(
                        item.Id,
                        device?.Name,
                        device?.LastIpMasked,
                        item.Data.IssuedAt,
                        item.Data.ExpiresAt,
                        item.Id == currentSessionId,
                        item.Data.ExpiresAt,
                        device?.LastLocation,
                        device is null ? null : new DateTimeOffset(DateTime.SpecifyKind(device.LastSeenAt, DateTimeKind.Utc)));
                })
                .OrderByDescending(session => session.IsCurrent)
                .ThenByDescending(session => session.CreatedAt)
                .ToList();

            return Results.Ok(new { sessions });
        })
        .RequireAuthorization()
        .WithOpenApi();

        group.MapDelete("/sessions/{sessionId}", async (
            string sessionId,
            HttpContext httpContext,
            IUserSessionTracker sessionTracker,
            IConnectionMultiplexer redis) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var currentSessionId = httpContext.Request.Cookies[HisHopeProtocolConstants.Cookies.BrowserSession];
            if (sessionId == currentSessionId)
                return Results.Problem(statusCode: 400,
                    extensions: new Dictionary<string, object?> { [ApiProblemExtensions.ErrorCode] = ApiErrorCodes.CurrentSessionCannotBeRevoked });

            // Only a session of the caller can be ended here; another user's session id is not found.
            var ownSessions = await sessionTracker.GetUserSessionsAsync(userId.Value.ToString());
            if (!ownSessions.Contains(sessionId, StringComparer.Ordinal))
                return Results.NotFound();

            var db = redis.GetDatabase();
            await db.KeyDeleteAsync($"session:{sessionId}");
            await sessionTracker.RemoveSessionAsync(userId.Value.ToString(), sessionId);

            return Results.NoContent();
        })
        .RequireAuthorization()
        .RequireCookieCsrf()
        .WithOpenApi();

        group.MapDelete("/sessions", async (
            HttpContext httpContext,
            IUserSessionTracker sessionTracker,
            IConnectionMultiplexer redis) =>
        {
            var userId = GetUserId(httpContext);
            if (userId is null) return Results.Unauthorized();

            var currentSessionId = httpContext.Request.Cookies[HisHopeProtocolConstants.Cookies.BrowserSession];
            var sessionIds = await sessionTracker.GetUserSessionsAsync(userId.Value.ToString());
            var db = redis.GetDatabase();
            var keys = sessionIds
                .Where(s => s != currentSessionId)
                .Select(s => (RedisKey)$"session:{s}")
                .ToArray();

            if (keys.Length > 0)
                await db.KeyDeleteAsync(keys);

            await sessionTracker.ClearUserSessionsAsync(userId.Value.ToString());

            if (currentSessionId is not null)
                await sessionTracker.AddSessionAsync(userId.Value.ToString(), currentSessionId);

            return Results.Ok(new { revoked = keys.Length });
        })
        .RequireAuthorization()
        .RequireCookieCsrf()
        .WithOpenApi();

        return group;
    }

    private static Guid? GetUserId(HttpContext httpContext)
    {
        var claim = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)
                    ?? httpContext.User.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Subject);
        return claim is not null && Guid.TryParse(claim.Value, out var id) ? id : null;
    }
}
