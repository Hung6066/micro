using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Google-style unfamiliar-device sign-in: the known-device registry, self-service device
/// management, "Có phải bạn không?" number matching, new sign-in notifications and
/// "Không phải tôi". Every browser signs in through the real /Account/Login, MFA and BFF
/// session exchange path.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class KnownDeviceEndpointTests(IdentityServiceTestFixture fixture)
{
    private const string Password = IdentityTestCredentials.Password;
    private const string ChromeWindows = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string FirefoxLinux = "Mozilla/5.0 (X11; Ubuntu; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0";
    private const string SafariIphone = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1";
    private const string Devices = IdentityApiRoutes.Auth + KnownDeviceEndpoints.DevicesSegment;
    private const string Prompts = IdentityApiRoutes.Auth + KnownDeviceEndpoints.SignInPromptsSegment;
    private const string ApprovalStart = IdentityApiRoutes.Auth + KnownDeviceEndpoints.DeviceApprovalStartSegment;
    private const string ApprovalPoll = IdentityApiRoutes.Auth + KnownDeviceEndpoints.DeviceApprovalPollSegment;

    [Fact]
    public async Task Mfa_sign_in_creates_a_trusted_device_and_a_second_browser_is_unfamiliar()
    {
        var user = await CreateUserAsync();
        using var first = await SignInAsync(user, ChromeWindows);

        var devices = await ListDevicesAsync(first);
        var device = Assert.Single(devices);
        Assert.Equal("Chrome trên Windows", device.GetProperty("name").GetString());
        Assert.Equal("Chrome", device.GetProperty("browser").GetString());
        Assert.Equal("Windows", device.GetProperty("os").GetString());
        Assert.Equal("desktop", device.GetProperty("deviceType").GetString());
        Assert.True(device.GetProperty("trusted").GetBoolean());
        Assert.True(device.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(1, device.GetProperty("activeSessions").GetInt32());
        foreach (var property in new[] { "id", "firstSeenAt", "lastSeenAt", "lastIpMasked", "approximateLocation" })
            Assert.True(device.TryGetProperty(property, out _), property);

        using var second = await StartSignInAsync(user, FirefoxLinux);
        var methods = await (await second.GetWithCookiesAsync(IdentityApiRoutes.MfaMethods)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(methods.GetProperty("isUnfamiliarDevice").GetBoolean());
        Assert.Contains("deviceApproval", methods.GetProperty("availableMethods").EnumerateArray().Select(item => item.GetString()));
        // A pending sign-in does not create a registry row.
        Assert.Equal(1, await CountDevicesAsync(user.Id));

        // The same browser signing in again is familiar.
        var again = await StartSignInAsync(user, ChromeWindows, first);
        var familiar = await (await again.GetWithCookiesAsync(IdentityApiRoutes.MfaMethods)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(familiar.GetProperty("isUnfamiliarDevice").GetBoolean());
        Assert.DoesNotContain("deviceApproval", familiar.GetProperty("availableMethods").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task Device_can_be_renamed_and_signed_out_alone()
    {
        var user = await CreateUserAsync();
        using var laptop = await SignInAsync(user, ChromeWindows);
        using var phone = await SignInAsync(user, SafariIphone);
        var phoneId = await CurrentDeviceIdAsync(phone);
        var laptopId = await CurrentDeviceIdAsync(laptop);
        Assert.NotEqual(phoneId, laptopId);

        Isolate(laptop);
        Assert.Equal(HttpStatusCode.NoContent,
            (await laptop.PutWithCookiesAsync($"{Devices}/{phoneId}", new { name = "  Điện thoại phòng khám  " })).StatusCode);
        Isolate(laptop);
        Assert.Equal(HttpStatusCode.BadRequest, (await laptop.PutWithCookiesAsync($"{Devices}/{phoneId}", new { name = "   " })).StatusCode);
        Isolate(laptop);
        Assert.Equal(HttpStatusCode.BadRequest, (await laptop.PutWithCookiesAsync($"{Devices}/{phoneId}", new { name = new string('x', 81) })).StatusCode);
        var renamed = (await ListDevicesAsync(laptop)).Single(item => item.GetProperty("id").GetGuid() == phoneId);
        Assert.Equal("Điện thoại phòng khám", renamed.GetProperty("name").GetString());

        Isolate(laptop);
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostWithCookiesAsync($"{Devices}/{phoneId}/sign-out")).StatusCode);

        // The phone's session and sign-in cookie are gone; the laptop keeps working.
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetWithCookiesAsync(Devices)).StatusCode);
        var remaining = await ListDevicesAsync(laptop);
        var laptopRow = remaining.Single(item => item.GetProperty("id").GetGuid() == laptopId);
        var phoneRow = remaining.Single(item => item.GetProperty("id").GetGuid() == phoneId);
        Assert.True(laptopRow.GetProperty("trusted").GetBoolean());
        Assert.Equal(1, laptopRow.GetProperty("activeSessions").GetInt32());
        Assert.False(phoneRow.GetProperty("trusted").GetBoolean());
        Assert.Equal(0, phoneRow.GetProperty("activeSessions").GetInt32());

        // Forget removes it from the list.
        Isolate(laptop);
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.DeleteWithCookiesAsync($"{Devices}/{phoneId}")).StatusCode);
        Assert.DoesNotContain(await ListDevicesAsync(laptop), item => item.GetProperty("id").GetGuid() == phoneId);
    }

    [Fact]
    public async Task Another_users_device_is_not_found()
    {
        var owner = await CreateUserAsync();
        var other = await CreateUserAsync();
        using var ownerBrowser = await SignInAsync(owner, ChromeWindows);
        using var otherBrowser = await SignInAsync(other, ChromeWindows);
        var ownerDevice = await CurrentDeviceIdAsync(ownerBrowser);

        Isolate(otherBrowser);
        Assert.Equal(HttpStatusCode.NotFound, (await otherBrowser.PutWithCookiesAsync($"{Devices}/{ownerDevice}", new { name = "mine" })).StatusCode);
        Isolate(otherBrowser);
        Assert.Equal(HttpStatusCode.NotFound, (await otherBrowser.PostWithCookiesAsync($"{Devices}/{ownerDevice}/sign-out")).StatusCode);
        Isolate(otherBrowser);
        Assert.Equal(HttpStatusCode.NotFound, (await otherBrowser.DeleteWithCookiesAsync($"{Devices}/{ownerDevice}")).StatusCode);
        Assert.Equal(1, Assert.Single(await ListDevicesAsync(ownerBrowser)).GetProperty("activeSessions").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.AnonymousClient.GetAsync(Devices)).StatusCode);
    }

    [Fact]
    public async Task Trusted_device_approves_a_new_sign_in_by_number_matching()
    {
        var user = await CreateUserAsync();
        using var trusted = await SignInAsync(user, ChromeWindows);
        using var newcomer = await StartSignInAsync(user, FirefoxLinux);

        var (promptId, number) = await StartApprovalAsync(newcomer);
        Assert.InRange(number, 10, 99);
        Assert.Equal(HttpStatusCode.Accepted, (await newcomer.GetWithCookiesAsync($"{ApprovalPoll}?promptId={promptId}")).StatusCode);

        // The new browser cannot list or answer prompts; the trusted one sees the three choices.
        var prompt = Assert.Single(await ListPromptsAsync(trusted), item => item.GetProperty("id").GetString() == promptId);
        var choices = prompt.GetProperty("choices").EnumerateArray().Select(item => item.GetInt32()).ToArray();
        Assert.Equal(3, choices.Length);
        Assert.Equal(3, choices.Distinct().Count());
        Assert.Contains(number, choices);
        Assert.Equal("Firefox", prompt.GetProperty("browser").GetString());
        Assert.Equal("Linux", prompt.GetProperty("os").GetString());
        foreach (var property in new[] { "createdAt", "expiresAt", "deviceName", "approximateLocation", "lastIpMasked" })
            Assert.True(prompt.TryGetProperty(property, out _), property);

        var otherUser = await CreateUserAsync();
        using var stranger = await SignInAsync(otherUser, ChromeWindows);
        Assert.Empty(await ListPromptsAsync(stranger));
        Isolate(stranger);
        Assert.Equal(HttpStatusCode.NotFound,
            (await stranger.PostWithCookiesAsync($"{Prompts}/{promptId}/approve", new { number })).StatusCode);

        Isolate(trusted);
        var approve = await trusted.PostWithCookiesAsync($"{Prompts}/{promptId}/approve", new { number });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.True((await approve.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("approved").GetBoolean());

        var poll = await newcomer.GetWithCookiesAsync($"{ApprovalPoll}?promptId={promptId}");
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        var completed = await poll.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("approved", completed.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(completed.GetProperty("redirectUrl").GetString()));

        // The approved browser is now a trusted device of its own.
        newcomer.ApplySetCookieHeaders(poll);
        await ExchangeSessionAsync(newcomer);
        var current = (await ListDevicesAsync(newcomer)).Single(item => item.GetProperty("isCurrent").GetBoolean());
        Assert.True(current.GetProperty("trusted").GetBoolean());
        Assert.Equal("Firefox", current.GetProperty("browser").GetString());
    }

    [Fact]
    public async Task Wrong_number_denies_the_prompt_and_three_denials_block_the_method()
    {
        var user = await CreateUserAsync();
        using var trusted = await SignInAsync(user, ChromeWindows);
        using var newcomer = await StartSignInAsync(user, FirefoxLinux);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var (promptId, number) = await StartApprovalAsync(newcomer);
            var prompt = (await ListPromptsAsync(trusted)).Single(item => item.GetProperty("id").GetString() == promptId);
            var wrong = prompt.GetProperty("choices").EnumerateArray().Select(item => item.GetInt32()).First(choice => choice != number);

            Isolate(trusted);
            var mismatch = await trusted.PostWithCookiesAsync($"{Prompts}/{promptId}/approve", new { number = wrong });
            Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
            Assert.Equal(KnownDeviceEndpoints.PromptMismatchErrorCode,
                (await mismatch.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());

            // The prompt is closed: the right number no longer helps and the browser sees the denial.
            Isolate(trusted);
            Assert.Equal(HttpStatusCode.Conflict, (await trusted.PostWithCookiesAsync($"{Prompts}/{promptId}/approve", new { number })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await newcomer.GetWithCookiesAsync($"{ApprovalPoll}?promptId={promptId}")).StatusCode);
        }

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            Assert.Equal(3, await db.SecuritySignalOutbox.CountAsync(item =>
                item.EventType == KnownDeviceEndpoints.PromptDeniedSignal && item.Subject == user.Id.ToString()));
        }

        Isolate(newcomer);
        var blocked = await newcomer.PostWithCookiesAsync(ApprovalStart);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains("device_approval_blocked", await blocked.Content.ReadAsStringAsync());
        var methods = await (await newcomer.GetWithCookiesAsync(IdentityApiRoutes.MfaMethods)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain("deviceApproval", methods.GetProperty("availableMethods").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task Privileged_account_is_not_offered_device_approval_when_passkeys_are_enforced()
    {
        var user = await CreateUserAsync(privileged: true);
        using var trusted = await SignInAsync(user, ChromeWindows);
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        try
        {
            using var warn = await StartSignInAsync(user, FirefoxLinux);
            Assert.Contains("deviceApproval", await AvailableMethodsAsync(warn));

            configuration[PrivilegedPasskeyPolicy.ModeKey] = "Enforce";
            using var enforced = await StartSignInAsync(user, SafariIphone);
            Assert.DoesNotContain("deviceApproval", await AvailableMethodsAsync(enforced));
            Isolate(enforced);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await enforced.PostWithCookiesAsync(ApprovalStart)).StatusCode);
        }
        finally
        {
            configuration[PrivilegedPasskeyPolicy.ModeKey] = null;
        }
    }

    [Fact]
    public async Task Privileged_account_with_a_passkey_is_not_offered_totp_and_gets_a_clear_refusal_when_enforced()
    {
        var user = await CreateUserAsync(privileged: true);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.PasskeyCredentials.Add(new PasskeyCredential
            {
                UserId = user.Id.ToString(), CredentialId = Convert.ToBase64String(Guid.NewGuid().ToByteArray()), PublicKey = "test"
            });
            await db.SaveChangesAsync();
        }

        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        try
        {
            using var warn = await StartSignInAsync(user, FirefoxLinux);
            Assert.Contains("totp", await AvailableMethodsAsync(warn));

            configuration[PrivilegedPasskeyPolicy.ModeKey] = "Enforce";
            using var enforced = await StartSignInAsync(user, SafariIphone);
            var methods = await AvailableMethodsAsync(enforced);
            Assert.DoesNotContain("totp", methods);
            Assert.Contains("passkey", methods);

            Isolate(enforced);
            var refused = await enforced.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { code = "000000" });
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("passkey_required", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());

            // A recovery code still finishes the sign-in (lost-passkey path).
            await CompleteMfaAsync(enforced, user);
        }
        finally
        {
            configuration[PrivilegedPasskeyPolicy.ModeKey] = null;
        }
    }

    [Fact]
    public async Task New_device_notification_is_queued_once_and_not_for_a_trusted_device()
    {
        var user = await CreateUserAsync(withPushToken: true);
        using var browser = await SignInAsync(user, ChromeWindows);

        var emails = await QueuedEmailsAsync(user.Id);
        var email = Assert.Single(emails);
        Assert.Equal(user.Email, email.To);
        Assert.Equal("new_device_sign_in", email.Kind);
        Assert.Contains("Chrome trên Windows", email.Body);
        Assert.Contains("không xác định", email.Body);
        Assert.Contains("/Account/NotMe?token=", email.Body);
        Assert.Contains("giờ Việt Nam", email.Body);
        Assert.Equal(1, await CountPushesAsync(user.Id));

        // Signing in again on the trusted browser queues nothing.
        var again = await StartSignInAsync(user, ChromeWindows, browser);
        await CompleteMfaAsync(again, user);
        Assert.Single(await QueuedEmailsAsync(user.Id));
        Assert.Equal(1, await CountPushesAsync(user.Id));

        // A second, new browser is announced.
        using var other = await SignInAsync(user, FirefoxLinux);
        Assert.Equal(2, (await QueuedEmailsAsync(user.Id)).Count);
        Assert.Equal(2, await CountPushesAsync(user.Id));
    }

    [Fact]
    public async Task Not_me_get_changes_nothing_and_post_locks_the_account_once()
    {
        var user = await CreateUserAsync();
        using var browser = await SignInAsync(user, ChromeWindows);
        var deviceId = await CurrentDeviceIdAsync(browser);
        var token = ExtractNotMeToken(Assert.Single(await QueuedEmailsAsync(user.Id)).Body);

        var page = await fixture.AnonymousClient.GetAsync($"{NotMeEndpoints.Route}?token={Uri.EscapeDataString(token)}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("method=\"post\"", await page.Content.ReadAsStringAsync());
        Assert.False((await LoadUserAsync(user.Id)).PasswordChangeRequired);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetWithCookiesAsync(Devices)).StatusCode);

        var post = await PostNotMeAsync(token);
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);

        Assert.True((await LoadUserAsync(user.Id)).PasswordChangeRequired);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetWithCookiesAsync(Devices)).StatusCode);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var device = await db.KnownDevices.AsNoTracking().SingleAsync(item => item.Id == deviceId);
            Assert.NotNull(device.RevokedAt);
            Assert.Null(device.TrustedAt);
            Assert.True(await db.SecuritySignalOutbox.AnyAsync(item =>
                item.EventType == NotMeEndpoints.NotMeSignal && item.Subject == user.Id.ToString()));
        }
        Assert.Contains(await QueuedEmailsAsync(user.Id), item => item.Kind == "password_reset_after_not_me");

        // Single use.
        Assert.Equal(HttpStatusCode.Conflict, (await PostNotMeAsync(token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostNotMeAsync("tampered-token")).StatusCode);

        // Password sign-in issues no session until the password is reset.
        using var retry = CreateBrowser(ChromeWindows);
        var login = await PostLoginAsync(retry, user);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith("/Account/Login?error=password_reset_required", login.Headers.Location?.ToString());
        Assert.Null(retry.GetCookieValue("hishop_oidc_mfa"));

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<IIdentityService>();
            var resetToken = await identity.GeneratePasswordResetTokenAsync(user.Email);
            await identity.ResetPasswordAsync(user.Email, resetToken, "Reset-After-NotMe-2026!");
        }
        Assert.False((await LoadUserAsync(user.Id)).PasswordChangeRequired);
    }

    [Fact]
    public async Task Administrator_can_read_a_users_known_devices()
    {
        var user = await CreateUserAsync();
        using var browser = await SignInAsync(user, ChromeWindows);
        var route = $"{IdentityApiRoutes.Admin}/users/{user.Id}/known-devices";

        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.AnonymousClient.GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetWithCookiesAsync(route)).StatusCode);

        using var admin = await fixture.CreateAuthenticatedSessionAsync();
        var response = await admin.GetWithCookiesAsync(route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var device = Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Equal("Chrome", device.GetProperty("browser").GetString());
        Assert.True(device.GetProperty("trusted").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetWithCookiesAsync($"{IdentityApiRoutes.Admin}/users/{Guid.NewGuid()}/known-devices")).StatusCode);
    }

    // ─── /Account/Devices, cookie CSRF ───

    [Fact]
    public async Task Devices_page_requires_the_sign_in_cookie_and_embeds_a_csrf_token()
    {
        var anonymous = await fixture.AnonymousClient.GetAsync(AccountDevicesPageEndpoints.Route);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Equal("/Account/Login?ReturnUrl=%2FAccount%2FDevices", anonymous.Headers.Location?.ToString());

        var user = await CreateUserAsync();
        using var browser = await SignInAsync(user, ChromeWindows);
        var page = await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountDevicesPageEndpoints.Route, csrf: null);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("<html lang=\"vi\">", html);
        Assert.Contains("Thiết bị của bạn", html);
        Assert.Contains("Có phải bạn đang đăng nhập?", html);
        Assert.Contains($"src=\"{AccountDevicesPageEndpoints.ScriptRoute}?v=", html);
        Assert.DoesNotContain("<script>", html);
        Assert.False(string.IsNullOrWhiteSpace(ExtractPageCsrf(html)));
        var csp = page.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self';", csp);
        Assert.Contains("no-store", page.Headers.CacheControl?.ToString());

        var script = await fixture.AnonymousClient.GetAsync(AccountDevicesPageEndpoints.ScriptRoute);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Contains("sign-in-prompts", await script.Content.ReadAsStringAsync());

        await SetPreferredLanguageAsync(user.Id, "en-US");
        var english = await (await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountDevicesPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync();
        Assert.Contains("<html lang=\"en\">", english);
        Assert.Contains("Your devices", english);
    }

    [Fact]
    public async Task Cookie_authenticated_device_changes_need_the_page_csrf_token()
    {
        var user = await CreateUserAsync();
        using var browser = await SignInAsync(user, ChromeWindows);
        var deviceId = await CurrentDeviceIdAsync(browser);
        var html = await (await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountDevicesPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync();
        var token = ExtractPageCsrf(html);

        // Reading needs no token.
        Assert.Equal(HttpStatusCode.OK, (await SendCookieOnlyAsync(browser, HttpMethod.Get, Devices, csrf: null)).StatusCode);

        var missing = await SendCookieOnlyAsync(browser, HttpMethod.Put, $"{Devices}/{deviceId}", csrf: null, new { name = "Laptop" });
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Contains(AccountPageCsrf.ErrorCode, await missing.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendCookieOnlyAsync(browser, HttpMethod.Put, $"{Devices}/{deviceId}", csrf: "forged", new { name = "Laptop" })).StatusCode);

        // A token minted for another user is refused as well.
        var other = await CreateUserAsync();
        var otherToken = AccountPageCsrf.Create(fixture.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(), other.Id);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendCookieOnlyAsync(browser, HttpMethod.Put, $"{Devices}/{deviceId}", csrf: otherToken, new { name = "Laptop" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await SendCookieOnlyAsync(browser, HttpMethod.Put, $"{Devices}/{deviceId}", csrf: token, new { name = "Laptop" })).StatusCode);
        Assert.Equal("Laptop", (await ListDevicesAsync(browser)).Single().GetProperty("name").GetString());
    }

    [Fact]
    public async Task Devices_page_session_answers_a_prompt_with_the_page_token()
    {
        var user = await CreateUserAsync();
        using var trusted = await SignInAsync(user, ChromeWindows);
        using var newcomer = await StartSignInAsync(user, FirefoxLinux);
        var (promptId, number) = await StartApprovalAsync(newcomer);
        var token = ExtractPageCsrf(await (await SendCookieOnlyAsync(trusted, HttpMethod.Get, AccountDevicesPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync());

        // The sign-in cookie alone (as on /Account/Devices) is bound to the trusted device.
        var prompts = await SendCookieOnlyAsync(trusted, HttpMethod.Get, Prompts, csrf: null);
        Assert.Contains(promptId, await prompts.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendCookieOnlyAsync(trusted, HttpMethod.Post, $"{Prompts}/{promptId}/approve", csrf: null, new { number })).StatusCode);
        var approve = await SendCookieOnlyAsync(trusted, HttpMethod.Post, $"{Prompts}/{promptId}/approve", token, new { number });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await newcomer.GetWithCookiesAsync($"{ApprovalPoll}?promptId={promptId}")).StatusCode);
    }

    [Fact]
    public async Task Pending_mfa_session_is_bound_to_the_device_of_the_sign_in()
    {
        var user = await CreateUserAsync();
        using var browser = await StartSignInAsync(user, ChromeWindows);
        var pendingSessionId = browser.GetCookieValue("hishop_sid");
        Assert.False(string.IsNullOrEmpty(pendingSessionId));

        Isolate(browser);
        var verify = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { recoveryCode = user.RecoveryCodes.Dequeue() });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        var session = await ReadSessionAsync(pendingSessionId!);
        Assert.NotNull(session);
        await using var scope = fixture.Services.CreateAsyncScope();
        var device = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().KnownDevices.AsNoTracking().SingleAsync(item => item.UserId == user.Id);
        Assert.Equal(device.Id, session!.KnownDeviceId);
    }

    // ─── Immediate revocation ───

    [Fact]
    public async Task Bearer_token_of_a_signed_out_device_is_refused_at_once()
    {
        var user = await CreateUserAsync();
        using var laptop = await SignInAsync(user, ChromeWindows);
        using var phone = await SignInAsync(user, SafariIphone);
        var phoneId = await CurrentDeviceIdAsync(phone);
        var phoneToken = await SessionJwtAsync(phone);
        var laptopToken = await SessionJwtAsync(laptop);
        Assert.Equal(phoneId.ToString(), ReadClaim(phoneToken, "known_device_id"));

        Assert.Equal(HttpStatusCode.OK, (await GetWithBearerAsync(phoneToken, Devices)).StatusCode);
        Isolate(laptop);
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostWithCookiesAsync($"{Devices}/{phoneId}/sign-out")).StatusCode);

        // The phone's token is still within its lifetime but is refused; the laptop's is not.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetWithBearerAsync(phoneToken, Devices)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetWithBearerAsync(laptopToken, Devices)).StatusCode);

        var blacklist = fixture.Services.GetRequiredService<His.Hope.Infrastructure.Security.ITokenBlacklistService>();
        Assert.NotNull(await blacklist.GetDeviceRevocationTimestampAsync(phoneId.ToString()));
        Assert.Null(await blacklist.GetDeviceRevocationTimestampAsync((await CurrentDeviceIdAsync(laptop)).ToString()));
        await using var scope = fixture.Services.CreateAsyncScope();
        Assert.NotNull((await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().KnownDevices.AsNoTracking()
            .SingleAsync(item => item.Id == phoneId)).SignedOutAt);
    }

    // ─── Other session types ───

    [Fact]
    public async Task Legacy_json_login_is_bound_to_a_known_device_and_ends_with_it()
    {
        var user = await CreateUserWithoutMfaAsync();
        using var browser = fixture.CreateSessionClient();
        browser.InnerClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", FirefoxLinux);
        var login = await browser.LoginAsync(user.Email, Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False(string.IsNullOrEmpty(browser.GetCookieValue(KnownDeviceRegistry.CookieName)));

        var sessionId = browser.GetCookieValue("hishop_sid")!;
        var session = await ReadSessionAsync(sessionId);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var device = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().KnownDevices.AsNoTracking().SingleAsync(item => item.UserId == user.Id);
            Assert.Equal(device.Id, session!.KnownDeviceId);
            Assert.Null(device.TrustedAt);
            Assert.Equal(device.Id.ToString(), ReadClaim(fixture.Services.GetRequiredService<His.Hope.Bff.Core.Authentication.SessionTokenProtector>().Unprotect(session.Jwt), "known_device_id"));
        }

        Isolate(browser);
        var current = await CurrentDeviceIdAsync(browser);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostWithCookiesAsync($"{Devices}/{current}/sign-out")).StatusCode);
        Assert.Null(await ReadSessionAsync(sessionId));
    }

    [Fact]
    public async Task Push_registration_of_a_device_session_is_revoked_with_the_device()
    {
        var user = await CreateUserAsync();
        using var laptop = await SignInAsync(user, ChromeWindows);
        using var phone = await SignInAsync(user, SafariIphone);
        var phoneId = await CurrentDeviceIdAsync(phone);

        Isolate(phone);
        Assert.Equal(HttpStatusCode.NoContent,
            (await phone.PostWithCookiesAsync("/api/v1/mobile/push-tokens", new { token = $"push-{Guid.NewGuid():N}", platform = "ios" })).StatusCode);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var registration = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().MobileDeviceRegistrations.AsNoTracking()
                .SingleAsync(item => item.UserId == user.Id.ToString());
            Assert.Equal(phoneId, registration.KnownDeviceId);
            Assert.Null(registration.RevokedAt);
        }

        Isolate(laptop);
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostWithCookiesAsync($"{Devices}/{phoneId}/sign-out")).StatusCode);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var registration = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().MobileDeviceRegistrations.AsNoTracking()
                .SingleAsync(item => item.UserId == user.Id.ToString());
            Assert.NotNull(registration.RevokedAt);
        }
    }

    [Fact]
    public async Task Approval_push_carries_the_prompt_id_as_data()
    {
        var user = await CreateUserAsync(withPushToken: true);
        using var trusted = await SignInAsync(user, ChromeWindows);
        using var newcomer = await StartSignInAsync(user, FirefoxLinux);
        var (promptId, _) = await StartApprovalAsync(newcomer);

        await using var scope = fixture.Services.CreateAsyncScope();
        var key = user.Id.ToString();
        var push = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().PushNotificationOutbox.AsNoTracking()
            .SingleAsync(item => item.UserId == key && item.Title == "Có phải bạn đang đăng nhập?");
        var data = His.Hope.IdentityService.Api.Services.PushData.Parse(push.DataJson);
        Assert.NotNull(data);
        Assert.Equal(NewDeviceSignInNotifier.SignInPromptPushType, data!["type"]);
        Assert.Equal(promptId, data["promptId"]);
    }

    [Fact]
    public async Task New_device_email_links_to_the_devices_page()
    {
        var user = await CreateUserAsync();
        using var browser = await SignInAsync(user, ChromeWindows);
        var email = Assert.Single(await QueuedEmailsAsync(user.Id));
        Assert.Contains("Xem thiết bị của bạn: ", email.Body);
        Assert.Contains("/Account/Devices", email.Body);
    }

    // ─── helpers ───

    private static string ExtractPageCsrf(string html)
    {
        var match = Regex.Match(html, "data-csrf-token=\"([^\"]+)\"");
        Assert.True(match.Success);
        return System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    /// <summary>Only the IdentityService sign-in cookie and the device cookie, like /Account/Devices without a BFF session.</summary>
    private static async Task<HttpResponseMessage> SendCookieOnlyAsync(
        SessionClient browser, HttpMethod method, string url, string? csrf, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        var cookies = new[] { "hishop_auth", KnownDeviceRegistry.CookieName }
            .Select(name => (name, value: browser.GetCookieValue(name)))
            .Where(cookie => !string.IsNullOrEmpty(cookie.value))
            .Select(cookie => $"{cookie.name}={cookie.value}");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        if (csrf is not null)
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"kd-cookie-{Guid.NewGuid():N}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await browser.InnerClient.SendAsync(request);
    }

    private async Task<HttpResponseMessage> GetWithBearerAsync(string token, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"kd-bearer-{Guid.NewGuid():N}");
        return await fixture.AnonymousClient.SendAsync(request);
    }

    private async Task<His.Hope.Bff.Core.Authentication.SessionData?> ReadSessionAsync(string sessionId)
    {
        var raw = await fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase().StringGetAsync($"session:{sessionId}");
        return raw.HasValue ? JsonSerializer.Deserialize<His.Hope.Bff.Core.Authentication.SessionData>(raw.ToString()) : null;
    }

    private async Task<string> SessionJwtAsync(SessionClient browser)
    {
        var session = await ReadSessionAsync(browser.GetCookieValue("hishop_sid")!);
        Assert.NotNull(session);
        return fixture.Services.GetRequiredService<His.Hope.Bff.Core.Authentication.SessionTokenProtector>().Unprotect(session!.Jwt);
    }

    private string? ReadClaim(string jwt, string type) =>
        fixture.Services.GetRequiredService<His.Hope.IdentityService.Infrastructure.Services.JwtTokenGenerator>()
            .GetPrincipalFromExpiredToken(jwt)?.FindFirst(type)?.Value;

    private async Task SetPreferredLanguageAsync(Guid userId, string language)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = await db.Users.SingleAsync(item => item.Id == userId);
        user.PreferredLanguage = language;
        await db.SaveChangesAsync();
    }

    private async Task<TestUser> CreateUserWithoutMfaAsync()
    {
        var id = Guid.NewGuid();
        var email = $"known-device-legacy-{id:N}@example.com";
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var created = await userManager.CreateAsync(new User
        {
            Id = id,
            UserName = $"known-device-legacy-{id:N}",
            Email = email,
            FirstName = "Legacy",
            LastName = "Login",
            IsActive = true,
            EmailConfirmed = true,
            LastPasswordChangedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        }, Password);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(error => error.Description)));
        return new TestUser(id, email, new Queue<string>());
    }

    private sealed record TestUser(Guid Id, string Email, Queue<string> RecoveryCodes);

    private async Task<TestUser> CreateUserAsync(bool privileged = false, bool withPushToken = false)
    {
        var id = Guid.NewGuid();
        var email = $"known-device-{id:N}@example.com";
        var codes = new Queue<string>(Enumerable.Range(0, 12).Select(index => $"kd-{id:N}-{index}"));
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var encryptor = scope.ServiceProvider.GetRequiredService<IMfaSecretEncryptor>();
        var totp = scope.ServiceProvider.GetRequiredService<TotpService>();
        var recovery = scope.ServiceProvider.GetRequiredService<RecoveryCodeService>();

        var user = new User
        {
            Id = id,
            UserName = $"known-device-{id:N}",
            Email = email,
            FirstName = "Known",
            LastName = "Device",
            IsActive = true,
            EmailConfirmed = true,
            TwoFactorEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        var created = await userManager.CreateAsync(user, Password);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(error => error.Description)));

        db.UserMfas.Add(new UserMfa
        {
            UserId = id,
            SecretKey = encryptor.Encrypt(totp.GenerateSecret()),
            IsEnabled = true,
            EnrolledAt = DateTime.UtcNow,
            RecoveryCodes = codes.Select(recovery.HashCode).ToArray(),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        if (privileged)
        {
            var group = new IamGroup
            {
                Key = $"openship-ops-known-device-{id:N}"[..48],
                DisplayName = "Ops",
                ScopeId = await ZeroTrustTestScopes.AnyScopeIdAsync(db)
            };
            db.IamGroups.Add(group);
            db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = id });
        }
        if (withPushToken)
        {
            db.MobileDeviceRegistrations.Add(new MobileDeviceRegistration
            {
                UserId = id.ToString(),
                Platform = "android",
                TokenHash = Guid.NewGuid().ToString("N"),
                TokenCiphertext = "not-a-real-token"
            });
        }
        await db.SaveChangesAsync();
        return new TestUser(id, email, codes);
    }

    private SessionClient CreateBrowser(string userAgent, SessionClient? reuse = null)
    {
        var browser = reuse ?? fixture.CreateSessionClient();
        browser.InnerClient.DefaultRequestHeaders.Remove("User-Agent");
        browser.InnerClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        Isolate(browser);
        return browser;
    }

    /// <summary>Password step only: the browser is left on the MFA page.</summary>
    private async Task<SessionClient> StartSignInAsync(TestUser user, string userAgent, SessionClient? sameBrowser = null)
    {
        var browser = CreateBrowser(userAgent, sameBrowser);
        var login = await PostLoginAsync(browser, user);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith("/Account/Mfa", login.Headers.Location?.ToString());
        return browser;
    }

    /// <summary>Password, a recovery code and the BFF session exchange, like the admin app.</summary>
    private async Task<SessionClient> SignInAsync(TestUser user, string userAgent)
    {
        var browser = await StartSignInAsync(user, userAgent);
        await CompleteMfaAsync(browser, user);
        return browser;
    }

    private async Task CompleteMfaAsync(SessionClient browser, TestUser user)
    {
        Isolate(browser);
        var verify = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { recoveryCode = user.RecoveryCodes.Dequeue() });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        browser.ApplySetCookieHeaders(verify);
        await ExchangeSessionAsync(browser);
    }

    private static async Task ExchangeSessionAsync(SessionClient browser)
    {
        var exchange = await browser.PostWithCookiesAsync(IdentityApiRoutes.SessionExchange, new { });
        Assert.Equal(HttpStatusCode.NoContent, exchange.StatusCode);
        browser.ApplySetCookieHeaders(exchange);
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(SessionClient browser, TestUser user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["email"] = user.Email,
                ["password"] = Password,
                ["returnUrl"] = IdentityApiRoutes.OidcAuthorize
            })
        };
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"kd-login-{Guid.NewGuid():N}");
        var cookies = new[] { KnownDeviceRegistry.CookieName, "hishop_sid" }
            .Select(name => (name, value: browser.GetCookieValue(name)))
            .Where(cookie => !string.IsNullOrEmpty(cookie.value))
            .Select(cookie => $"{cookie.name}={cookie.value}")
            .ToArray();
        if (cookies.Length > 0)
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        var response = await browser.InnerClient.SendAsync(request);
        browser.ApplySetCookieHeaders(response);
        return response;
    }

    private async Task<(string PromptId, int Number)> StartApprovalAsync(SessionClient browser)
    {
        Isolate(browser);
        var start = await browser.PostWithCookiesAsync(ApprovalStart);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var body = await start.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(120000, body.GetProperty("expiresInMs").GetInt32());
        return (body.GetProperty("promptId").GetString()!, body.GetProperty("number").GetInt32());
    }

    private static async Task<IReadOnlyList<string?>> AvailableMethodsAsync(SessionClient browser) =>
        (await (await browser.GetWithCookiesAsync(IdentityApiRoutes.MfaMethods)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("availableMethods").EnumerateArray().Select(item => item.GetString()).ToList();

    private static async Task<List<JsonElement>> ListDevicesAsync(SessionClient browser)
    {
        var response = await browser.GetWithCookiesAsync(Devices);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
    }

    private static async Task<List<JsonElement>> ListPromptsAsync(SessionClient browser)
    {
        var response = await browser.GetWithCookiesAsync(Prompts);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
    }

    private static async Task<Guid> CurrentDeviceIdAsync(SessionClient browser) =>
        (await ListDevicesAsync(browser)).Single(item => item.GetProperty("isCurrent").GetBoolean()).GetProperty("id").GetGuid();

    private static void Isolate(SessionClient browser) => browser.RateLimitKey = $"kd-{Guid.NewGuid():N}";

    private async Task<int> CountDevicesAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().KnownDevices.CountAsync(item => item.UserId == userId);
    }

    private async Task<int> CountPushesAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var key = userId.ToString();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().PushNotificationOutbox.CountAsync(item => item.UserId == key);
    }

    private async Task<User> LoadUserAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.AsNoTracking().SingleAsync(item => item.Id == userId);
    }

    private async Task<List<IdentityEmailMessage>> QueuedEmailsAsync(Guid userId)
    {
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        return (await redis.ListRangeAsync(IdentityEmailOutbox.Key))
            .Select(item => JsonSerializer.Deserialize<IdentityEmailMessage>(item.ToString())!)
            .Where(item => item.UserId == userId)
            .ToList();
    }

    private async Task<HttpResponseMessage> PostNotMeAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, NotMeEndpoints.Route)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token })
        };
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"kd-notme-{Guid.NewGuid():N}");
        return await fixture.AnonymousClient.SendAsync(request);
    }

    private static string ExtractNotMeToken(string body)
    {
        var match = Regex.Match(body, @"/Account/NotMe\?token=(\S+)");
        Assert.True(match.Success, body);
        return Uri.UnescapeDataString(match.Groups[1].Value);
    }
}
