using System.Security.Claims;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Self-service "Bảo mật tài khoản" for every user, in the style of /Account/Devices: a
/// server-rendered shell on the IdentityService sign-in cookie, filled by
/// /api/v1/auth/identity-security.js from the JSON endpoints (MFA status and enrolment,
/// passkeys, recovery codes, sessions, password change). The page embeds the CSRF token the
/// cookie-authenticated changes need, and whether the account is privileged so the script can
/// explain the second-factor rules the server enforces.
/// </summary>
public static class AccountSecurityPageEndpoints
{
    public const string Route = "/Account/Security";
    public const string ScriptRoute = "/api/v1/auth/identity-security.js";
    public const string ScriptVersion = "20261202-security";

    public static void MapAccountSecurityPage(this WebApplication app)
    {
        app.MapGet(Route, async (
            HttpContext httpContext,
            UserManager<User> userManager,
            IdentityDbContext db,
            IConfiguration configuration,
            IDataProtectionProvider dataProtection,
            CancellationToken ct) =>
        {
            if (httpContext.User.Identity?.IsAuthenticated != true ||
                !Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? httpContext.User.FindFirstValue(HisHopeProtocolConstants.Claims.Subject), out var userId))
                return Results.Redirect($"/Account/Login?ReturnUrl={Uri.EscapeDataString(Route)}");

            var user = await userManager.FindByIdAsync(userId.ToString());
            if (user is null || !user.IsActive)
                return Results.Redirect($"/Account/Login?ReturnUrl={Uri.EscapeDataString(Route)}");

            var policy = new PrivilegedPasskeyPolicy(db, configuration);
            var english = user.PreferredLanguage?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;
            var html = BuildPage(new SecurityPageModel(
                english,
                AccountPageCsrf.Create(dataProtection, userId),
                user.Email ?? user.UserName ?? string.Empty,
                await policy.IsPrivilegedAsync(userId, ct),
                policy.Mode.ToString().ToLowerInvariant(),
                !string.IsNullOrEmpty(user.PasswordHash)));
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
            var scriptPath = IdentityAdminEndpoints.ResolveIdentityScriptPath(app.Environment, "identity-security.js");
            if (!File.Exists(scriptPath))
                return Results.NotFound();
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            context.Response.Headers.Pragma = "no-cache";
            return Results.File(scriptPath, "text/javascript; charset=utf-8");
        })
        .AllowAnonymous()
        .ExcludeFromDescription();
    }

    internal sealed record SecurityPageModel(
        bool English, string CsrfToken, string Account, bool Privileged, string PasskeyPolicy, bool HasPassword);

    internal static string BuildPage(SecurityPageModel model)
    {
        var english = model.English;
        string T(string vi, string en) => AccountDevicesPageEndpoints.Encode(english ? en : vi);
        string E(string value) => AccountDevicesPageEndpoints.Encode(value);
        var lang = english ? "en" : "vi";
        var reauthReturn = E($"/Account/Login?returnUrl={Uri.EscapeDataString(Route)}");
        var privilegedNote = model.Privileged
            ? $"""<p class="inline-note">{T("Tài khoản đặc quyền: luôn phải còn ít nhất một yếu tố xác thực thứ hai, và khi chính sách khoá bảo mật đang bắt buộc thì không thể xoá khoá bảo mật cuối cùng.", "Privileged account: it must always keep a second factor, and while the passkey policy is enforced its last passkey cannot be removed.")}</p>"""
            : string.Empty;
        var passwordSection = model.HasPassword
            ? $$"""
      <section class="panel" aria-labelledby="password-title">
        <h2 id="password-title">{{T("Đổi mật khẩu", "Change password")}}</h2>
        <form id="password-form" class="stack" autocomplete="on">
          <label>{{T("Mật khẩu hiện tại", "Current password")}}<input id="current-password" type="password" autocomplete="current-password" required maxlength="256"></label>
          <label>{{T("Mật khẩu mới", "New password")}}<input id="new-password" type="password" autocomplete="new-password" required maxlength="256"></label>
          <label>{{T("Nhập lại mật khẩu mới", "Repeat the new password")}}<input id="confirm-password" type="password" autocomplete="new-password" required maxlength="256"></label>
          <div class="actions"><button class="btn" type="submit">{{T("Đổi mật khẩu", "Change password")}}</button></div>
        </form>
        <p class="hint">{{T("Sau khi đổi mật khẩu, mọi phiên đăng nhập khác sẽ kết thúc.", "After the change every other session ends.")}}</p>
      </section>
"""
            : string.Empty;
        return $$"""
<!doctype html>
<html lang="{{lang}}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="referrer" content="no-referrer">
<title>{{T("Bảo mật tài khoản", "Account security")}} - His.Hope</title>
<style>
*{box-sizing:border-box}
body{margin:0;min-height:100vh;background:#eef3ef;color:#18251f;font:15px Arial,sans-serif;padding:32px 16px}
[hidden]{display:none!important}
.page{max-width:760px;margin:0 auto}
.brand{display:flex;align-items:center;gap:12px;margin-bottom:18px;color:#174b38;font-weight:800;letter-spacing:.02em}
.brand-mark{display:grid;place-items:center;width:40px;height:40px;border-radius:14px;background:#174b38;color:#fff;font-size:24px}
.card{background:#fff;border:1px solid #dbe6df;border-radius:24px;box-shadow:0 18px 45px #153b2a18;padding:30px}
.eyebrow{font-size:11px;font-weight:700;letter-spacing:.16em;text-transform:uppercase;color:#277553;margin-bottom:10px}
h1{margin:0 0 10px;font-size:30px;line-height:1.12}
h2{margin:0 0 10px;font-size:19px}
.intro{margin:0 0 16px;color:#5f7067;line-height:1.6}
.nav{display:flex;gap:14px;flex-wrap:wrap;margin:0 0 18px}
.nav a{color:#216344;font-weight:700}
.feedback{min-height:22px;margin:0 0 12px;line-height:1.5;color:#325744}
.inline-alert{margin:0 0 16px;padding:12px 14px;border-radius:12px;background:#fff1ed;border:1px solid #ffd5c9;color:#9f2f1f;line-height:1.5}
.inline-note{margin:0 0 16px;padding:12px 14px;border-radius:12px;background:#f3f8f5;border:1px solid #cfe2d6;color:#2d4c3c;line-height:1.5}
.stepup{margin:0 0 16px;padding:14px;border-radius:14px;background:#fffaf0;border:2px solid #d79a2b;color:#4a3b12;line-height:1.5}
.stepup form{margin-top:10px}
.panel{padding:20px 0;border-top:1px solid #e3ebe6}
.panel:first-of-type{border-top:0}
.status{margin:0 0 10px;color:#4f6158;line-height:1.6}
.badge{display:inline-block;padding:2px 9px;border-radius:999px;font-size:12px;font-weight:700}
.badge-on{background:#e3f2e9;color:#216344;border:1px solid #b9dcc8}
.badge-off{background:#f3f4f3;color:#5f7067;border:1px solid #dde2df}
.badge-current{background:#174b38;color:#fff}
.item-list{list-style:none;margin:0 0 12px;padding:0;display:grid;gap:10px}
.item{padding:14px;border:1px solid #dbe6df;border-radius:14px;background:#fbfdfc}
.item-head{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin-bottom:4px;font-weight:800}
.meta{margin:0;color:#4f6158;line-height:1.6;font-size:14px}
.actions{display:flex;gap:8px;flex-wrap:wrap;margin-top:10px}
.btn{display:inline-flex;align-items:center;justify-content:center;min-height:40px;padding:0 14px;border-radius:12px;border:1px solid #216344;background:#216344;color:#fff;font:700 14px Arial,sans-serif;cursor:pointer}
.btn:hover{background:#1b5439}
.btn:disabled{cursor:not-allowed;opacity:.6}
.btn-secondary{background:#fff;color:#1d392e;border-color:#b9c9bf}
.btn-secondary:hover{background:#f6faf7}
.btn-danger{background:#9f2f1f;border-color:#9f2f1f}
.btn-danger:hover{background:#85271a}
.btn:focus-visible,input:focus,a:focus-visible{outline:3px solid rgba(47,125,85,.25);outline-offset:2px}
.confirm{margin-top:10px;padding:10px 12px;border-radius:12px;background:#fff1ed;border:1px solid #ffd5c9;color:#7d2417;line-height:1.5}
.stack{display:grid;gap:10px;max-width:420px}
.stack label{display:grid;gap:4px;font-weight:700;font-size:14px}
input[type=text],input[type=password]{min-height:40px;padding:0 12px;border:1px solid #b9c9bf;border-radius:10px;font:inherit}
.enroll{margin-top:12px;padding:16px;border:1px solid #dbe6df;border-radius:16px;background:#fbfdfc}
.qr{display:inline-block;padding:12px;background:#fff;border:1px solid #dbe6df;border-radius:12px;line-height:0}
.qr svg{width:200px;height:200px}
.secret{font:600 15px monospace;letter-spacing:.08em;overflow-wrap:anywhere}
.codes{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:6px;margin:10px 0;padding:12px;border:1px dashed #b9c9bf;border-radius:12px;background:#fff;font:600 15px monospace}
.hint,.support{margin-top:12px;font-size:13px;color:#607067;line-height:1.5}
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
    <section id="security-root" class="card" data-lang="{{lang}}" data-csrf-token="{{E(model.CsrfToken)}}" data-privileged="{{(model.Privileged ? "true" : "false")}}" data-passkey-policy="{{E(model.PasskeyPolicy)}}">
      <div class="eyebrow">{{T("Bảo mật tài khoản", "Account security")}}</div>
      <h1>{{T("Bảo mật tài khoản", "Account security")}}</h1>
      <p class="intro">{{T("Cách đăng nhập và các phiên của", "Sign-in methods and sessions of")}} <strong>{{E(model.Account)}}</strong>.</p>
      <nav class="nav"><a href="{{AccountDevicesPageEndpoints.Route}}">{{T("Thiết bị của bạn", "Your devices")}}</a><a href="/Account/Logout">{{T("Đăng xuất", "Sign out")}}</a></nav>
      {{privilegedNote}}
      <p id="security-status" class="feedback" role="status" aria-live="polite">{{T("Đang tải…", "Loading…")}}</p>
      <p id="security-error" class="inline-alert" role="alert" hidden></p>
      <div id="stepup-panel" class="stepup" hidden>
        <p>{{T("Thao tác này cần xác thực lại bằng yếu tố thứ hai trong 15 phút gần đây.", "This change needs a second-factor sign-in within the last 15 minutes.")}} <span id="stepup-passkey" hidden>{{T("Tài khoản đặc quyền phải dùng khoá bảo mật (passkey).", "A privileged account must use its passkey.")}}</span></p>
        <form method="post" action="/Account/Logout"><input type="hidden" name="returnUrl" value="{{reauthReturn}}"><button class="btn" type="submit">{{T("Đăng nhập lại để xác nhận", "Sign in again to confirm")}}</button></form>
      </div>

      <section class="panel" aria-labelledby="totp-title">
        <h2 id="totp-title">{{T("Ứng dụng xác thực", "Authenticator app")}}</h2>
        <p id="totp-status" class="status"></p>
        <div class="actions">
          <button id="totp-enable" class="btn" type="button" hidden>{{T("Bật ứng dụng xác thực", "Turn on the authenticator app")}}</button>
          <button id="totp-disable" class="btn btn-danger" type="button" hidden>{{T("Tắt ứng dụng xác thực", "Turn off the authenticator app")}}</button>
        </div>
        <div id="totp-confirm" class="confirm" hidden></div>
        <div id="totp-enroll" class="enroll" hidden>
          <p>{{T("1. Quét mã QR bằng ứng dụng xác thực (Google Authenticator, Microsoft Authenticator…) hoặc nhập khoá bí mật.", "1. Scan the QR code with your authenticator app (Google Authenticator, Microsoft Authenticator…) or enter the secret key.")}}</p>
          <div id="totp-qr" class="qr" role="img" aria-label="{{T("Mã QR thiết lập", "Set-up QR code")}}"></div>
          <p>{{T("Khoá bí mật:", "Secret key:")}} <span id="totp-secret" class="secret"></span></p>
          <p>{{T("2. Lưu các mã khôi phục này ở nơi an toàn. Chúng chỉ hiện một lần.", "2. Keep these recovery codes somewhere safe. They are shown only once.")}}</p>
          <div id="totp-codes" class="codes"></div>
          <form id="totp-verify" class="stack">
            <label>{{T("3. Nhập mã 6 số trong ứng dụng", "3. Enter the 6-digit code from the app")}}<input id="totp-code" type="text" inputmode="numeric" autocomplete="one-time-code" pattern="[0-9]{6}" maxlength="6" required></label>
            <div class="actions"><button class="btn" type="submit">{{T("Xác nhận và bật", "Confirm and turn on")}}</button><button id="totp-cancel" class="btn btn-secondary" type="button">{{T("Huỷ", "Cancel")}}</button></div>
          </form>
        </div>
      </section>

      <section class="panel" aria-labelledby="passkey-title">
        <h2 id="passkey-title">{{T("Khoá bảo mật (passkey)", "Passkeys")}}</h2>
        <p id="passkey-status" class="status"></p>
        <ul id="passkey-list" class="item-list"></ul>
        <div class="actions"><button id="passkey-add" class="btn" type="button">{{T("Thêm khoá bảo mật", "Add a passkey")}}</button></div>
      </section>

      <section class="panel" aria-labelledby="recovery-title">
        <h2 id="recovery-title">{{T("Mã khôi phục", "Recovery codes")}}</h2>
        <p id="recovery-status" class="status"></p>
        <div class="actions"><button id="recovery-regenerate" class="btn btn-secondary" type="button" hidden>{{T("Tạo mã mới", "Generate new codes")}}</button></div>
        <div id="recovery-confirm" class="confirm" hidden></div>
        <div id="recovery-codes" hidden>
          <p>{{T("Mã mới (chỉ hiện một lần, các mã cũ không còn dùng được):", "New codes (shown only once; the old codes no longer work):")}}</p>
          <div id="recovery-code-list" class="codes"></div>
        </div>
      </section>

      <section class="panel" aria-labelledby="sessions-title">
        <h2 id="sessions-title">{{T("Phiên đăng nhập", "Sessions")}}</h2>
        <p id="sessions-status" class="status"></p>
        <ul id="session-list" class="item-list"></ul>
        <div class="actions"><button id="sessions-revoke-others" class="btn btn-secondary" type="button" hidden>{{T("Đăng xuất mọi phiên khác", "Sign out all other sessions")}}</button></div>
      </section>
{{passwordSection}}
      <p class="support">{{T("Mỗi thay đổi về bảo mật đều được ghi nhật ký.", "Every security change is recorded in the audit log.")}} <a href="{{AccountDevicesPageEndpoints.Route}}">{{T("Xem thiết bị của bạn", "Review your devices")}}</a></p>
      <noscript><p class="inline-alert">{{T("Trang này cần JavaScript.", "This page needs JavaScript.")}}</p></noscript>
    </section>
  </main>
  <script src="{{ScriptRoute}}?v={{ScriptVersion}}" defer></script>
</body>
</html>
""";
    }
}
