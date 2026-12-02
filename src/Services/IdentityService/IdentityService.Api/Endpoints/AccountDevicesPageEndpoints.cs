using System.Net;
using System.Security.Claims;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Self-service "Thiết bị của bạn" for every user (admin-app is admin-only): a
/// server-rendered shell on the IdentityService sign-in cookie, filled by
/// /api/v1/auth/identity-devices.js from the existing JSON endpoints (devices, sign-in
/// prompts). The page embeds the CSRF token those cookie-authenticated calls need.
/// </summary>
public static class AccountDevicesPageEndpoints
{
    public const string Route = "/Account/Devices";
    public const string ScriptRoute = "/api/v1/auth/identity-devices.js";
    public const string ScriptVersion = "20261130-devices";

    public static void MapAccountDevicesPage(this WebApplication app)
    {
        app.MapGet(Route, async (
            HttpContext httpContext,
            UserManager<User> userManager,
            IDataProtectionProvider dataProtection) =>
        {
            if (httpContext.User.Identity?.IsAuthenticated != true ||
                !Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? httpContext.User.FindFirstValue(HisHopeProtocolConstants.Claims.Subject), out var userId))
                return Results.Redirect($"/Account/Login?ReturnUrl={Uri.EscapeDataString(Route)}");

            var user = await userManager.FindByIdAsync(userId.ToString());
            if (user is null || !user.IsActive)
                return Results.Redirect($"/Account/Login?ReturnUrl={Uri.EscapeDataString(Route)}");

            var english = user.PreferredLanguage?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;
            var html = BuildPage(english, AccountPageCsrf.Create(dataProtection, userId), user.Email ?? user.UserName ?? string.Empty);
            httpContext.Response.OnStarting(() =>
            {
                IdentityServiceEndpointExtensions.SetIdentityHtmlSecurityHeaders(httpContext);
                httpContext.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
                httpContext.Response.Headers.Pragma = "no-cache";
                httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
                return Task.CompletedTask;
            });
            return Results.Content(html, "text/html; charset=utf-8");
        })
        .AllowAnonymous()
        .ExcludeFromDescription();

        app.MapGet(ScriptRoute, (HttpContext context) =>
        {
            var scriptPath = IdentityAdminEndpoints.ResolveIdentityScriptPath(app.Environment, "identity-devices.js");
            if (!File.Exists(scriptPath))
                return Results.NotFound();
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            context.Response.Headers.Pragma = "no-cache";
            return Results.File(scriptPath, "text/javascript; charset=utf-8");
        })
        .AllowAnonymous()
        .ExcludeFromDescription();
    }

    /// <summary>HTML-escapes markup characters only, so Vietnamese text stays readable UTF-8.</summary>
    internal static string Encode(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal)
        .Replace("'", "&#39;", StringComparison.Ordinal);

    internal static string BuildPage(bool english, string csrfToken, string account)
    {
        string T(string vi, string en) => Encode(english ? en : vi);
        var lang = english ? "en" : "vi";
        return $$"""
<!doctype html>
<html lang="{{lang}}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="referrer" content="no-referrer">
<title>{{T("Thiết bị của bạn", "Your devices")}} - His.Hope</title>
<style>
*{box-sizing:border-box}
body{margin:0;min-height:100vh;background:#eef3ef;color:#18251f;font:15px Arial,sans-serif;padding:32px 16px}
[hidden]{display:none!important}
.page{max-width:720px;margin:0 auto}
.brand{display:flex;align-items:center;gap:12px;margin-bottom:18px;color:#174b38;font-weight:800;letter-spacing:.02em}
.brand-mark{display:grid;place-items:center;width:40px;height:40px;border-radius:14px;background:#174b38;color:#fff;font-size:24px}
.card{background:#fff;border:1px solid #dbe6df;border-radius:24px;box-shadow:0 18px 45px #153b2a18;padding:30px}
.eyebrow{font-size:11px;font-weight:700;letter-spacing:.16em;text-transform:uppercase;color:#277553;margin-bottom:10px}
h1{margin:0 0 10px;font-size:30px;line-height:1.12}
h2{margin:0 0 12px;font-size:19px}
.intro{margin:0 0 20px;color:#5f7067;line-height:1.6}
.feedback{min-height:22px;margin:0 0 12px;line-height:1.5;color:#325744}
.inline-alert{margin:0 0 16px;padding:12px 14px;border-radius:12px;background:#fff1ed;border:1px solid #ffd5c9;color:#9f2f1f;line-height:1.5}
.prompt-panel{margin:0 0 22px;padding:18px;border:2px solid #d79a2b;border-radius:18px;background:#fffaf0}
.prompt{padding:12px 0;border-top:1px solid #f0dfb8}
.prompt:first-of-type{border-top:0;padding-top:0}
.prompt p{margin:0 0 10px;line-height:1.5;color:#4a3b12}
.choices{display:flex;gap:10px;flex-wrap:wrap;margin:0 0 10px}
.choice{min-width:76px;min-height:64px;border-radius:16px;border:1px solid #216344;background:#fff;color:#174b38;font:800 28px Arial,sans-serif;cursor:pointer}
.choice:hover{background:#f6faf7}
.device-list{list-style:none;margin:0;padding:0;display:grid;gap:12px}
.device{padding:16px;border:1px solid #dbe6df;border-radius:16px;background:#fbfdfc}
.device-head{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:6px}
.device-name{font-weight:800;font-size:16px}
.badge{display:inline-block;padding:2px 9px;border-radius:999px;font-size:12px;font-weight:700}
.badge-current{background:#174b38;color:#fff}
.badge-trusted{background:#e3f2e9;color:#216344;border:1px solid #b9dcc8}
.badge-untrusted{background:#f3f4f3;color:#5f7067;border:1px solid #dde2df}
.meta{margin:0;color:#4f6158;line-height:1.6;font-size:14px}
.actions{display:flex;gap:8px;flex-wrap:wrap;margin-top:12px}
.btn{display:inline-flex;align-items:center;justify-content:center;min-height:40px;padding:0 14px;border-radius:12px;border:1px solid #216344;background:#216344;color:#fff;font:700 14px Arial,sans-serif;cursor:pointer}
.btn:hover{background:#1b5439}
.btn:disabled{cursor:not-allowed;opacity:.6}
.btn-secondary{background:#fff;color:#1d392e;border-color:#b9c9bf}
.btn-secondary:hover{background:#f6faf7}
.btn-danger{background:#9f2f1f;border-color:#9f2f1f}
.btn-danger:hover{background:#85271a}
.btn:focus-visible,.choice:focus-visible,input:focus{outline:3px solid rgba(47,125,85,.25);outline-offset:2px}
.confirm{margin-top:10px;padding:10px 12px;border-radius:12px;background:#fff1ed;border:1px solid #ffd5c9;color:#7d2417;line-height:1.5}
.rename{display:flex;gap:8px;flex-wrap:wrap;margin-top:10px}
.rename input{flex:1 1 220px;min-height:40px;padding:0 12px;border:1px solid #b9c9bf;border-radius:10px;font:inherit}
.support{margin-top:20px;font-size:13px;color:#607067;line-height:1.5}
.support a{color:#216344}
@media (max-width:640px){
  body{padding:0}
  .page{max-width:none}
  .card{min-height:100vh;border-radius:0;border:0;box-shadow:none;padding:26px 18px 32px}
}
</style>
</head>
<body>
  <main class="page">
    <div class="brand"><span class="brand-mark" aria-hidden="true">+</span>His.Hope</div>
    <section id="devices-root" class="card" data-lang="{{lang}}" data-csrf-token="{{Encode(csrfToken)}}">
      <div class="eyebrow">{{T("Bảo mật tài khoản", "Account security")}}</div>
      <h1>{{T("Thiết bị của bạn", "Your devices")}}</h1>
      <p class="intro">{{T("Các trình duyệt và thiết bị đã đăng nhập vào", "Browsers and devices signed in to")}} <strong>{{Encode(account)}}</strong>. {{T("Nếu bạn không nhận ra một thiết bị, hãy đăng xuất hoặc xoá thiết bị đó và đổi mật khẩu.", "If you do not recognise a device, sign it out or remove it and change your password.")}}</p>
      <section id="prompt-panel" class="prompt-panel" hidden aria-live="polite">
        <h2>{{T("Có phải bạn đang đăng nhập?", "Is it you trying to sign in?")}}</h2>
        <div id="prompt-list"></div>
      </section>
      <p id="devices-status" class="feedback" role="status" aria-live="polite">{{T("Đang tải…", "Loading…")}}</p>
      <p id="devices-error" class="inline-alert" role="alert" hidden></p>
      <ul id="device-list" class="device-list"></ul>
      <p class="support">{{T("Thiết bị tin cậy có thể xác nhận đăng nhập mới bằng cách chọn đúng số. Đăng xuất một thiết bị kết thúc mọi phiên của thiết bị đó; xoá thiết bị còn khiến lần đăng nhập sau được coi là thiết bị mới.", "A trusted device can confirm a new sign-in by choosing the right number. Signing a device out ends all of its sessions; removing it also makes its next sign-in count as a new device.")}}
      <br><a href="{{AccountSecurityPageEndpoints.Route}}">{{T("Bảo mật tài khoản: xác thực hai lớp, khoá bảo mật, mật khẩu", "Account security: two-step verification, passkeys, password")}}</a>
      <br><a href="/Account/Logout">{{T("Đăng xuất khỏi trình duyệt này", "Sign out of this browser")}}</a></p>
      <noscript><p class="inline-alert">{{T("Trang này cần JavaScript.", "This page needs JavaScript.")}}</p></noscript>
    </section>
  </main>
  <script src="{{ScriptRoute}}?v={{ScriptVersion}}" defer></script>
</body>
</html>
""";
    }
}
