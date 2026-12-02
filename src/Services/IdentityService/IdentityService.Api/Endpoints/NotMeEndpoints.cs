using System.Net;
using System.Text.Json;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Api.Services;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.Infrastructure.Audit;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// "Không phải tôi" from a new sign-in notification. GET only renders a confirmation page;
/// the POST (carrying the single-use token from the link) ends every session, blocks the
/// reported device, requires a password reset and e-mails a reset token.
/// </summary>
public static class NotMeEndpoints
{
    public const string Route = "/Account/NotMe";
    public const string NotMeSignal = "known-device-not-me";

    public static void MapNotMeEndpoints(this WebApplication app)
    {
        app.MapGet(Route, async (
            HttpContext httpContext,
            IDataProtectionProvider dataProtection,
            IConnectionMultiplexer redis) =>
        {
            var token = httpContext.Request.Query["token"].FirstOrDefault();
            var payload = NotMeTokens.Read(dataProtection, token);
            if (payload is null)
                return Page(httpContext, StatusCodes.Status400BadRequest, InvalidBody);
            if (await NotMeTokens.IsUsedAsync(redis.GetDatabase(), payload))
                return Page(httpContext, StatusCodes.Status409Conflict, UsedBody);

            return Page(httpContext, StatusCodes.Status200OK, $"""
                <h1>Không phải bạn đăng nhập?</h1>
                <p>Nếu bạn không thực hiện lần đăng nhập này, hãy xác nhận bên dưới. Hệ thống sẽ:</p>
                <ul>
                  <li>đăng xuất tài khoản khỏi mọi thiết bị;</li>
                  <li>chặn thiết bị vừa đăng nhập;</li>
                  <li>yêu cầu bạn đặt lại mật khẩu (chúng tôi gửi mã đặt lại qua email).</li>
                </ul>
                <form method="post" action="{Route}">
                  <input type="hidden" name="token" value="{WebUtility.HtmlEncode(token)}">
                  <button type="submit" class="btn">Đây không phải tôi, bảo vệ tài khoản</button>
                </form>
                <p class="muted">Nếu chính bạn vừa đăng nhập, chỉ cần đóng trang này.</p>
                """);
        })
        .AllowAnonymous();

        app.MapPost(Route, async (
            HttpContext httpContext,
            IDataProtectionProvider dataProtection,
            IConnectionMultiplexer redis,
            IdentityDbContext db,
            UserManager<User> userManager,
            IIdentityService identityService,
            IUserSessionTracker sessionTracker,
            IAuditService audit,
            ILogger<KnownDeviceRegistry> logger,
            CancellationToken ct) =>
        {
            var form = await httpContext.Request.ReadFormAsync(ct);
            var payload = NotMeTokens.Read(dataProtection, form["token"].FirstOrDefault());
            if (payload is null)
                return Page(httpContext, StatusCodes.Status400BadRequest, InvalidBody);

            var redisDb = redis.GetDatabase();
            var user = await userManager.FindByIdAsync(payload.UserId.ToString());
            if (user is null)
                return Page(httpContext, StatusCodes.Status400BadRequest, InvalidBody);
            if (!await NotMeTokens.TryConsumeAsync(redisDb, payload))
                return Page(httpContext, StatusCodes.Status409Conflict, UsedBody);

            // Password first: from here on a password sign-in issues no session.
            user.PasswordChangeRequired = true;
            await userManager.UpdateSecurityStampAsync(user);

            var device = await db.KnownDevices.SingleOrDefaultAsync(
                item => item.Id == payload.KnownDeviceId && item.UserId == payload.UserId, ct);
            if (device is not null)
            {
                device.TrustedAt = null;
                device.RevokedAt ??= DateTime.UtcNow;
                device.SignedOutAt = DateTime.UtcNow;
            }
            db.SecuritySignalOutbox.Add(new SecuritySignalOutbox
            {
                EventType = NotMeSignal,
                Subject = payload.UserId.ToString(),
                PayloadJson = JsonSerializer.Serialize(new
                {
                    eventType = NotMeSignal,
                    subject = payload.UserId.ToString(),
                    severity = "critical",
                    knownDeviceId = payload.KnownDeviceId,
                    deviceName = device?.Name,
                    lastIpMasked = device?.LastIpMasked,
                    occurredAt = DateTime.UtcNow
                })
            });
            await db.SaveChangesAsync(ct);

            await UserSessionRevocation.RevokeAllAsync(httpContext.RequestServices, payload.UserId, ct, reason: "not_me");
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordKnownDevice("not_me");
            await KnownDeviceSessions.DeleteAllSessionsAsync(redisDb, sessionTracker, payload.UserId);
            await KnownDeviceSessions.SignOutDeviceAsync(redisDb, sessionTracker, null, null, payload.UserId, payload.KnownDeviceId, ct,
                httpContext.RequestServices.GetService<His.Hope.Infrastructure.Security.ITokenBlacklistService>());
            await AdminAudit.LogAsync(audit, httpContext, "KNOWN_DEVICE_NOT_ME", "KnownDevice",
                $"{payload.UserId:D}/{payload.KnownDeviceId:D}", ct);

            // Same reset token as the forgot-password flow, queued like the notification.
            if (!string.IsNullOrWhiteSpace(user.Email))
            {
                try
                {
                    var resetToken = await identityService.GeneratePasswordResetTokenAsync(user.Email, ct);
                    await IdentityEmailOutbox.EnqueueAsync(redisDb, new IdentityEmailMessage(
                        user.Email,
                        "Đặt lại mật khẩu — His.Hope",
                        $"""
                        Bạn đã báo một lần đăng nhập không phải của bạn. Mọi phiên đăng nhập đã được kết thúc.
                        Hãy đặt lại mật khẩu trước khi đăng nhập lại.

                        Mã đặt lại mật khẩu của bạn: {resetToken}
                        """,
                        "password_reset_after_not_me",
                        user.Id,
                        DateTimeOffset.UtcNow));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Password reset e-mail after \"not me\" could not be queued for {UserId}.", user.Id);
                }
            }

            return Page(httpContext, StatusCodes.Status200OK, """
                <h1>Tài khoản của bạn đã được bảo vệ</h1>
                <p>Mọi phiên đăng nhập đã kết thúc và thiết bị đó đã bị chặn.</p>
                <p>Chúng tôi đã gửi mã đặt lại mật khẩu tới email của bạn. Bạn cần đặt lại mật khẩu trước khi đăng nhập lại.</p>
                <p>Sau khi đặt lại mật khẩu, hãy đăng nhập và kiểm tra danh sách thiết bị: <a href="/Account/Devices">Xem thiết bị của bạn</a>.</p>
                """);
        })
        .AllowAnonymous()
        .DisableAntiforgery()
        .RequireRateLimiting("auth");
    }

    private const string InvalidBody = """
        <h1>Liên kết không hợp lệ</h1>
        <p>Liên kết này không hợp lệ hoặc đã hết hạn (liên kết có hiệu lực 7 ngày).</p>
        <p>Nếu bạn nghi ngờ tài khoản bị xâm nhập, hãy đổi mật khẩu và liên hệ bộ phận hỗ trợ.</p>
        """;

    private const string UsedBody = """
        <h1>Liên kết đã được sử dụng</h1>
        <p>Yêu cầu này đã được xử lý: mọi phiên đã kết thúc và bạn cần đặt lại mật khẩu trước khi đăng nhập.</p>
        """;

    private static IResult Page(HttpContext httpContext, int statusCode, string body)
    {
        httpContext.Response.OnStarting(() =>
        {
            IdentityServiceEndpointExtensions.SetIdentityHtmlSecurityHeaders(httpContext);
            httpContext.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            return Task.CompletedTask;
        });
        return Results.Content($$"""
            <!doctype html>
            <html lang="vi">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Bảo vệ tài khoản - His.Hope</title>
            <style>
            body{margin:0;min-height:100vh;background:#eef3ef;color:#18251f;font:15px Arial,sans-serif;padding:32px 16px}
            .card{max-width:560px;margin:0 auto;background:#fff;border:1px solid #dbe6df;border-radius:24px;padding:30px}
            h1{margin:0 0 12px;font-size:26px}
            p,li{line-height:1.6;color:#33463c}
            .btn{min-height:50px;width:100%;margin-top:12px;border-radius:14px;border:1px solid #9f2f1f;background:#9f2f1f;color:#fff;font:700 15px Arial,sans-serif;cursor:pointer}
            .muted{color:#66756c;font-size:13px}
            </style>
            </head>
            <body><main class="card">{{body}}</main></body>
            </html>
            """, "text/html; charset=utf-8", System.Text.Encoding.UTF8, statusCode);
    }
}
