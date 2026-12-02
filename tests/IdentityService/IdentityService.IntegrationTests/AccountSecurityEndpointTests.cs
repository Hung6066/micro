using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Application.DevicePosture;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.KnownDevices;
using His.Hope.IdentityService.Application.Services;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.Bff.Core.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Self-service account security: the /Account/Security page, passkey list and removal,
/// recovery code regeneration, turning the authenticator off (privileged-account guards and
/// fresh MFA), session ownership, and User.LastLoginAt on completed interactive sign-ins.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class AccountSecurityEndpointTests(IdentityServiceTestFixture fixture)
{
    private const string Password = IdentityTestCredentials.Password;
    private const string Passkeys = AccountSecurityEndpoints.PasskeysRoute;
    private const string RecoveryCodes = IdentityApiRoutes.Auth + AccountSecurityEndpoints.RecoveryCodesSegment;
    private const string DisableTotp = IdentityApiRoutes.Auth + AccountSecurityEndpoints.DisableTotpSegment;

    // ─── page ───

    [Fact]
    public async Task Security_page_redirects_anonymous_users_to_sign_in()
    {
        var anonymous = await fixture.AnonymousClient.GetAsync(AccountSecurityPageEndpoints.Route);
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Equal("/Account/Login?ReturnUrl=%2FAccount%2FSecurity", anonymous.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Security_page_renders_for_a_signed_in_user_with_csrf_token_and_static_script()
    {
        var user = await CreateUserAsync();
        using var browser = await SignInWithRecoveryCodeAsync(user);

        var page = await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountSecurityPageEndpoints.Route, csrf: null);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("<html lang=\"vi\">", html);
        Assert.Contains("Bảo mật tài khoản", html);
        Assert.Contains(user.Email, html);
        Assert.Contains("data-privileged=\"false\"", html);
        Assert.Contains($"src=\"{AccountSecurityPageEndpoints.ScriptRoute}?v=", html);
        Assert.Contains($"href=\"{AccountDevicesPageEndpoints.Route}\"", html);
        Assert.Contains("id=\"password-form\"", html);
        Assert.DoesNotContain("<script>", html);
        Assert.False(string.IsNullOrWhiteSpace(ExtractPageCsrf(html)));
        Assert.Contains("script-src 'self';", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("no-store", page.Headers.CacheControl?.ToString());

        var script = await fixture.AnonymousClient.GetAsync(AccountSecurityPageEndpoints.ScriptRoute);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        var source = await script.Content.ReadAsStringAsync();
        Assert.Contains("/mfa/recovery-codes", source);
        Assert.Contains("passkeys/register/options", source);

        await SetPreferredLanguageAsync(user.Id, "en-US");
        var english = await (await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountSecurityPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync();
        Assert.Contains("<html lang=\"en\">", english);
        Assert.Contains("Account security", english);

        // The devices page links here.
        var devices = await (await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountDevicesPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync();
        Assert.Contains($"href=\"{AccountSecurityPageEndpoints.Route}\"", devices);
    }

    [Fact]
    public async Task Security_page_marks_a_privileged_account()
    {
        var user = await CreateUserAsync(privileged: true);
        using var browser = await SignInWithRecoveryCodeAsync(user);
        var html = await (await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountSecurityPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync();
        Assert.Contains("data-privileged=\"true\"", html);
    }

    [Fact]
    public async Task Cookie_authenticated_security_changes_need_the_page_csrf_token()
    {
        var user = await CreateUserAsync(passkeys: 2);
        using var browser = await SignInWithRecoveryCodeAsync(user);
        var token = ExtractPageCsrf(await (await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountSecurityPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync());
        var passkeyId = await FirstPasskeyIdAsync(user.Id);

        // Reading needs no token.
        Assert.Equal(HttpStatusCode.OK, (await SendCookieOnlyAsync(browser, HttpMethod.Get, Passkeys, csrf: null)).StatusCode);

        foreach (var (method, url) in new[] { (HttpMethod.Post, RecoveryCodes), (HttpMethod.Post, DisableTotp), (HttpMethod.Delete, $"{Passkeys}/{passkeyId}"), (HttpMethod.Delete, IdentityApiRoutes.Sessions) })
        {
            var missing = await SendCookieOnlyAsync(browser, method, url, csrf: null);
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            Assert.Contains(AccountPageCsrf.ErrorCode, await missing.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Forbidden, (await SendCookieOnlyAsync(browser, method, url, csrf: "forged")).StatusCode);
        }

        // With the token the request reaches the endpoint: a recovery code is not a fresh second factor.
        var stepUp = await SendCookieOnlyAsync(browser, HttpMethod.Post, RecoveryCodes, token);
        Assert.Equal(HttpStatusCode.Forbidden, stepUp.StatusCode);
        Assert.Equal("step_up_required", await ErrorCodeAsync(stepUp));
        Assert.Equal(2, await CountPasskeysAsync(user.Id));
    }

    [Fact]
    public async Task Page_session_after_a_fresh_authenticator_sign_in_regenerates_recovery_codes()
    {
        var user = await CreateUserAsync();
        using var browser = await StartSignInAsync(user);
        var verify = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { code = CurrentTotp(user.Secret) });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        browser.ApplySetCookieHeaders(verify);
        var token = ExtractPageCsrf(await (await SendCookieOnlyAsync(browser, HttpMethod.Get, AccountSecurityPageEndpoints.Route, csrf: null)).Content.ReadAsStringAsync());

        var response = await SendCookieOnlyAsync(browser, HttpMethod.Post, RecoveryCodes, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AccountSecurityEndpoints.RecoveryCodeCount,
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recoveryCodes").GetArrayLength());
    }

    // ─── passkeys ───

    [Fact]
    public async Task Passkey_list_returns_only_the_callers_passkeys()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.AnonymousClient.GetAsync(Passkeys)).StatusCode);
        var user = await CreateUserAsync(passkeys: 2);
        await CreateUserAsync(passkeys: 1);

        var response = await BearerAsync(HttpMethod.Get, Passkeys, await UserTokenAsync(user.Id, ["pwd"]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var passkeys = body.GetProperty("passkeys").EnumerateArray().ToList();
        Assert.Equal(2, passkeys.Count);
        Assert.All(passkeys, item => Assert.Equal(6, item.GetProperty("label").GetString()!.Length));
        Assert.False(body.GetProperty("privileged").GetBoolean());
    }

    [Fact]
    public async Task Passkey_removal_needs_fresh_mfa_is_audited_and_cannot_touch_another_users_passkey()
    {
        var user = await CreateUserAsync(passkeys: 2);
        var other = await CreateUserAsync(passkeys: 1);
        var passkeyId = await FirstPasskeyIdAsync(user.Id);

        var passwordOnly = await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{passkeyId}", await UserTokenAsync(user.Id, ["pwd"]));
        Assert.Equal(HttpStatusCode.Forbidden, passwordOnly.StatusCode);
        Assert.Equal("step_up_required", await ErrorCodeAsync(passwordOnly));
        var stale = await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{passkeyId}",
            await UserTokenAsync(user.Id, ["pwd", "otp"], authTime: DateTimeOffset.UtcNow.AddMinutes(-20)));
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);

        var fresh = await UserTokenAsync(user.Id, ["pwd", "otp"]);
        Assert.Equal(HttpStatusCode.NotFound,
            (await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{await FirstPasskeyIdAsync(other.Id)}", fresh)).StatusCode);
        Assert.Equal(1, await CountPasskeysAsync(other.Id));

        Assert.Equal(HttpStatusCode.NoContent, (await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{passkeyId}", fresh)).StatusCode);
        Assert.Equal(1, await CountPasskeysAsync(user.Id));
        Assert.True(await AuditedAsync("PASSKEY_REMOVE", passkeyId.ToString("D")));
    }

    [Fact]
    public async Task Last_passkey_of_a_privileged_account_cannot_be_removed_while_the_policy_is_enforced()
    {
        var user = await CreateUserAsync(privileged: true, passkeys: 1);
        var passkeyId = await FirstPasskeyIdAsync(user.Id);
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        try
        {
            configuration[PrivilegedPasskeyPolicy.ModeKey] = "Enforce";
            // Under Enforce the step-up of a privileged account must itself be a passkey.
            var otpOnly = await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{passkeyId}",
                await UserTokenAsync(user.Id, ["pwd", "otp"], privileged: true));
            Assert.Equal("passkey_step_up_required", await ErrorCodeAsync(otpOnly));

            var response = await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{passkeyId}",
                await UserTokenAsync(user.Id, ["pwd", "passkey"], privileged: true));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(AccountSecurityEndpoints.LastPrivilegedPasskeyErrorCode, await ErrorCodeAsync(response));
            Assert.Equal(1, await CountPasskeysAsync(user.Id));
        }
        finally
        {
            configuration[PrivilegedPasskeyPolicy.ModeKey] = null;
        }
    }

    [Fact]
    public async Task Privileged_account_keeps_a_second_factor_when_its_last_passkey_is_removed()
    {
        var withoutTotp = await CreateUserAsync(privileged: true, passkeys: 1, withTotp: false);
        var refused = await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{await FirstPasskeyIdAsync(withoutTotp.Id)}",
            await UserTokenAsync(withoutTotp.Id, ["pwd", "passkey"], privileged: true));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(AccountSecurityEndpoints.PrivilegedSecondFactorErrorCode, await ErrorCodeAsync(refused));

        // With the authenticator app still on (Warn mode) the last passkey may go.
        var withTotp = await CreateUserAsync(privileged: true, passkeys: 1);
        Assert.Equal(HttpStatusCode.NoContent, (await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{await FirstPasskeyIdAsync(withTotp.Id)}",
            await UserTokenAsync(withTotp.Id, ["pwd", "otp"], privileged: true))).StatusCode);
        Assert.Equal(0, await CountPasskeysAsync(withTotp.Id));
        Assert.True((await LoadUserAsync(withTotp.Id)).TwoFactorEnabled);
    }

    [Fact]
    public async Task Removing_the_last_factor_of_a_regular_account_turns_two_step_sign_in_off()
    {
        var user = await CreateUserAsync(passkeys: 1, withTotp: false);
        await SetTwoFactorAsync(user.Id, true);

        Assert.Equal(HttpStatusCode.NoContent, (await BearerAsync(HttpMethod.Delete, $"{Passkeys}/{await FirstPasskeyIdAsync(user.Id)}",
            await UserTokenAsync(user.Id, ["pwd", "passkey"]))).StatusCode);

        Assert.False((await LoadUserAsync(user.Id)).TwoFactorEnabled);
    }

    // ─── recovery codes ───

    [Fact]
    public async Task Recovery_codes_are_regenerated_once_with_fresh_mfa_and_the_old_ones_stop_working()
    {
        var user = await CreateUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await BearerAsync(HttpMethod.Post, RecoveryCodes, await UserTokenAsync(user.Id, ["pwd"]))).StatusCode);

        var response = await BearerAsync(HttpMethod.Post, RecoveryCodes, await UserTokenAsync(user.Id, ["pwd", "otp"]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var codes = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recoveryCodes")
            .EnumerateArray().Select(code => code.GetString()!).ToArray();
        Assert.Equal(AccountSecurityEndpoints.RecoveryCodeCount, codes.Length);
        await using var scope = fixture.Services.CreateAsyncScope();
        var recovery = scope.ServiceProvider.GetRequiredService<RecoveryCodeService>();
        var mfa = await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().UserMfas.AsNoTracking().SingleAsync(item => item.UserId == user.Id);
        Assert.Equal(codes.Select(recovery.HashCode).OrderBy(hash => hash), mfa.RecoveryCodes.OrderBy(hash => hash));
        Assert.DoesNotContain(recovery.HashCode(user.RecoveryCodes.Peek()), mfa.RecoveryCodes);
        Assert.Equal(0, mfa.BackupCodesUsed);
        Assert.True(await AuditedAsync("MFA_RECOVERY_CODES_REGENERATE", user.Id.ToString("D")));

        var status = await (await BearerAsync(HttpMethod.Get, IdentityApiRoutes.Mfa + "/status", await UserTokenAsync(user.Id, ["pwd", "otp"])))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(AccountSecurityEndpoints.RecoveryCodeCount, status.GetProperty("recoveryCodesRemaining").GetInt32());
    }

    [Fact]
    public async Task Recovery_codes_need_the_authenticator_app()
    {
        var user = await CreateUserAsync(passkeys: 1, withTotp: false);
        var response = await BearerAsync(HttpMethod.Post, RecoveryCodes, await UserTokenAsync(user.Id, ["pwd", "passkey"]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ─── authenticator off ───

    [Fact]
    public async Task Authenticator_is_turned_off_with_fresh_mfa_and_two_step_sign_in_follows_the_passkeys()
    {
        var plain = await CreateUserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await BearerAsync(HttpMethod.Post, DisableTotp, await UserTokenAsync(plain.Id, ["pwd"]))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await BearerAsync(HttpMethod.Post, DisableTotp, await UserTokenAsync(plain.Id, ["pwd", "otp"]))).StatusCode);
        Assert.False(await HasMfaRowAsync(plain.Id));
        Assert.False((await LoadUserAsync(plain.Id)).TwoFactorEnabled);
        Assert.True(await AuditedAsync("MFA_TOTP_DISABLE", plain.Id.ToString("D")));
        Assert.Equal(HttpStatusCode.BadRequest, (await BearerAsync(HttpMethod.Post, DisableTotp, await UserTokenAsync(plain.Id, ["pwd", "otp"]))).StatusCode);

        var withPasskey = await CreateUserAsync(passkeys: 1);
        Assert.Equal(HttpStatusCode.OK, (await BearerAsync(HttpMethod.Post, DisableTotp, await UserTokenAsync(withPasskey.Id, ["pwd", "otp"]))).StatusCode);
        Assert.True((await LoadUserAsync(withPasskey.Id)).TwoFactorEnabled);
    }

    [Fact]
    public async Task Privileged_account_without_a_passkey_cannot_turn_the_authenticator_off()
    {
        var user = await CreateUserAsync(privileged: true);
        var response = await BearerAsync(HttpMethod.Post, DisableTotp, await UserTokenAsync(user.Id, ["pwd", "otp"], privileged: true));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(AccountSecurityEndpoints.PrivilegedSecondFactorErrorCode, await ErrorCodeAsync(response));
        Assert.True(await HasMfaRowAsync(user.Id));
    }

    [Fact]
    public async Task Enrolling_an_authenticator_next_to_a_passkey_needs_fresh_mfa()
    {
        var user = await CreateUserAsync(passkeys: 1, withTotp: false);
        var refused = await BearerAsync(HttpMethod.Post, IdentityApiRoutes.MfaEnroll, await UserTokenAsync(user.Id, ["pwd"]));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("step_up_required", await ErrorCodeAsync(refused));

        Assert.Equal(HttpStatusCode.OK,
            (await BearerAsync(HttpMethod.Post, IdentityApiRoutes.MfaEnroll, await UserTokenAsync(user.Id, ["pwd", "passkey"]))).StatusCode);
    }

    // ─── sessions ───

    [Fact]
    public async Task Another_users_session_cannot_be_signed_out()
    {
        var owner = await CreateUserAsync();
        var attacker = await CreateUserAsync();
        var sessionId = Guid.NewGuid().ToString("N");
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        await redis.StringSetAsync($"session:{sessionId}", JsonSerializer.Serialize(new SessionData
        {
            UserId = owner.Id.ToString(),
            Jwt = "not-a-token",
            Permissions = [],
            CsrfToken = Guid.NewGuid().ToString("N"),
            UserAgentHash = "test",
            IssuedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        }), TimeSpan.FromMinutes(10));
        await fixture.Services.GetRequiredService<IUserSessionTracker>().AddSessionAsync(owner.Id.ToString(), sessionId);

        var response = await BearerAsync(HttpMethod.Delete, $"{IdentityApiRoutes.Sessions}/{sessionId}", await UserTokenAsync(attacker.Id, ["pwd"]));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(await redis.KeyExistsAsync($"session:{sessionId}"));
        Assert.Equal(HttpStatusCode.NoContent,
            (await BearerAsync(HttpMethod.Delete, $"{IdentityApiRoutes.Sessions}/{sessionId}", await UserTokenAsync(owner.Id, ["pwd"]))).StatusCode);
        Assert.False(await redis.KeyExistsAsync($"session:{sessionId}"));
    }

    [Fact]
    public async Task Session_list_shows_live_sessions_with_their_device_and_drops_ended_ones()
    {
        var owner = await CreateUserAsync();
        var device = new KnownDevice
        {
            UserId = owner.Id,
            DeviceTokenHash = Guid.NewGuid().ToString("N"),
            Name = "Chrome on Windows",
            Browser = "Chrome",
            Os = "Windows",
            DeviceType = "desktop",
            LastLocation = "Hanoi, VN",
            LastIpMasked = "203.0.113.x"
        };
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.KnownDevices.Add(device);
            await db.SaveChangesAsync();
        }
        var live = Guid.NewGuid().ToString("N");
        var ended = Guid.NewGuid().ToString("N");
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        await redis.StringSetAsync($"session:{live}", JsonSerializer.Serialize(new SessionData
        {
            UserId = owner.Id.ToString(),
            Jwt = "not-a-token",
            Permissions = [],
            CsrfToken = Guid.NewGuid().ToString("N"),
            UserAgentHash = "test",
            IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            KnownDeviceId = device.Id
        }), TimeSpan.FromMinutes(10));
        var tracker = fixture.Services.GetRequiredService<IUserSessionTracker>();
        await tracker.AddSessionAsync(owner.Id.ToString(), live);
        await tracker.AddSessionAsync(owner.Id.ToString(), ended); // its session key already expired

        var response = await BearerAsync(HttpMethod.Get, IdentityApiRoutes.Sessions, await UserTokenAsync(owner.Id, ["pwd"]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sessions = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sessions").EnumerateArray().ToArray();
        var only = Assert.Single(sessions);
        Assert.Equal(live, only.GetProperty("sessionId").GetString());
        Assert.Equal("Chrome on Windows", only.GetProperty("deviceInfo").GetString());
        Assert.Equal("Hanoi, VN", only.GetProperty("location").GetString());
        Assert.Equal("203.0.113.x", only.GetProperty("ipAddress").GetString());
        Assert.Equal(JsonValueKind.String, only.GetProperty("expiresAt").ValueKind);
        Assert.DoesNotContain(ended, await tracker.GetUserSessionsAsync(owner.Id.ToString()));
    }

    // ─── last login (item 7a) ───

    [Fact]
    public async Task Last_login_is_set_when_an_mfa_sign_in_completes_not_at_the_password_step()
    {
        var user = await CreateUserAsync();
        Assert.Null((await LoadUserAsync(user.Id)).LastLoginAt);
        using var browser = await StartSignInAsync(user);
        Assert.Null((await LoadUserAsync(user.Id)).LastLoginAt);

        var before = DateTime.UtcNow.AddSeconds(-5);
        await CompleteWithRecoveryCodeAsync(browser, user);

        var lastLogin = (await LoadUserAsync(user.Id)).LastLoginAt;
        Assert.NotNull(lastLogin);
        Assert.True(lastLogin >= before);
    }

    [Fact]
    public async Task Completed_and_failed_sign_ins_are_counted_on_the_identity_meter()
    {
        var measurements = new List<(string Name, Dictionary<string, string?> Tags)>();
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.MeterName)
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            var map = new Dictionary<string, string?>();
            foreach (var tag in tags)
                map[tag.Key] = tag.Value?.ToString();
            lock (measurements) measurements.Add((instrument.Name, map));
        });
        listener.Start();

        var user = await CreateUserAsync();
        using var browser = await StartSignInAsync(user);
        var wrong = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { code = "000000" == CurrentTotp(user.Secret) ? "111111" : "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        await CompleteWithRecoveryCodeAsync(browser, user);

        lock (measurements)
        {
            Assert.Contains(measurements, item => item.Name == "identity_mfa_challenge_total");
            Assert.Contains(measurements, item => item.Name == "identity_signin_failed_total" &&
                item.Tags["stage"] == "mfa" && item.Tags["reason"] == "mfa_invalid");
            Assert.Contains(measurements, item => item.Name == "identity_signin_completed_total" &&
                item.Tags["method"] == "password" && item.Tags["mfa"] == "recovery_code" && item.Tags["client_tier"] == "default");
            Assert.Contains(measurements, item => item.Name == "identity_known_device_total" && item.Tags["event"] == "new");
            Assert.DoesNotContain(measurements, item => item.Tags.Values.Any(value => value is not null &&
                (value.Contains(user.Email, StringComparison.OrdinalIgnoreCase) || value.Contains(user.Id.ToString(), StringComparison.OrdinalIgnoreCase))));
        }
    }

    [Fact]
    public async Task Last_login_is_set_for_a_password_only_sign_in_even_without_device_tracking()
    {
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        var tracked = await CreateUserAsync(withTotp: false);
        using (var browser = CreateBrowser())
        {
            var login = await PostLoginAsync(browser, tracked.Email);
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            Assert.DoesNotContain("/Account/Mfa", login.Headers.Location?.ToString());
        }
        Assert.NotNull((await LoadUserAsync(tracked.Id)).LastLoginAt);

        var untracked = await CreateUserAsync(withTotp: false);
        try
        {
            configuration[UnfamiliarDevicePolicy.ModeKey] = "Off";
            using var browser = CreateBrowser();
            Assert.Equal(HttpStatusCode.Redirect, (await PostLoginAsync(browser, untracked.Email)).StatusCode);
        }
        finally
        {
            configuration[UnfamiliarDevicePolicy.ModeKey] = null;
        }
        Assert.NotNull((await LoadUserAsync(untracked.Id)).LastLoginAt);
    }

    // ─── helpers ───

    private sealed record TestUser(Guid Id, string Email, string Secret, Queue<string> RecoveryCodes);

    private async Task<TestUser> CreateUserAsync(bool privileged = false, int passkeys = 0, bool withTotp = true)
    {
        var id = Guid.NewGuid();
        var email = $"account-security-{id:N}@example.com";
        var codes = new Queue<string>(Enumerable.Range(0, 6).Select(index => $"as-{id:N}-{index}"));
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var encryptor = scope.ServiceProvider.GetRequiredService<IMfaSecretEncryptor>();
        var totp = scope.ServiceProvider.GetRequiredService<TotpService>();
        var recovery = scope.ServiceProvider.GetRequiredService<RecoveryCodeService>();
        var secret = totp.GenerateSecret();

        var created = await userManager.CreateAsync(new User
        {
            Id = id,
            UserName = $"account-security-{id:N}",
            Email = email,
            FirstName = "Account",
            LastName = "Security",
            IsActive = true,
            EmailConfirmed = true,
            TwoFactorEnabled = withTotp,
            LastPasswordChangedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        }, Password);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(error => error.Description)));

        if (withTotp)
        {
            db.UserMfas.Add(new UserMfa
            {
                UserId = id,
                SecretKey = encryptor.Encrypt(secret),
                IsEnabled = true,
                EnrolledAt = DateTime.UtcNow,
                RecoveryCodes = codes.Select(recovery.HashCode).ToArray(),
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }
        for (var index = 0; index < passkeys; index++)
        {
            db.PasskeyCredentials.Add(new PasskeyCredential
            {
                UserId = id.ToString(),
                CredentialId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                PublicKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)),
                CreatedAt = DateTime.UtcNow.AddMinutes(index)
            });
        }
        if (privileged)
        {
            var group = new IamGroup
            {
                Key = $"openship-ops-account-security-{id:N}"[..48],
                DisplayName = "Ops",
                ScopeId = await ZeroTrustTestScopes.AnyScopeIdAsync(db)
            };
            db.IamGroups.Add(group);
            db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = id });
        }
        await db.SaveChangesAsync();
        return new TestUser(id, email, secret, codes);
    }

    private async Task<string> UserTokenAsync(Guid userId, string[] authenticationMethods, bool privileged = false, DateTimeOffset? authTime = null)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var tokenGenerator = scope.ServiceProvider.GetRequiredService<JwtTokenGenerator>();
        var user = (await userManager.FindByIdAsync(userId.ToString()))!;
        var claims = new List<Claim>
        {
            new("auth_time", (authTime ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        if (privileged)
            claims.Add(new Claim(ZeroTrustClaims.PrivilegedAccount, "true"));
        return tokenGenerator.GenerateAccessToken(user, [], [], authenticationMethods, claims).token;
    }

    private async Task<HttpResponseMessage> BearerAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"as-bearer-{Guid.NewGuid():N}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await fixture.AnonymousClient.SendAsync(request);
    }

    private SessionClient CreateBrowser()
    {
        var browser = fixture.CreateSessionClient();
        browser.InnerClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        browser.RateLimitKey = $"as-{Guid.NewGuid():N}";
        return browser;
    }

    private async Task<SessionClient> StartSignInAsync(TestUser user)
    {
        var browser = CreateBrowser();
        var login = await PostLoginAsync(browser, user.Email);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.StartsWith("/Account/Mfa", login.Headers.Location?.ToString());
        return browser;
    }

    private async Task<SessionClient> SignInWithRecoveryCodeAsync(TestUser user)
    {
        var browser = await StartSignInAsync(user);
        await CompleteWithRecoveryCodeAsync(browser, user);
        return browser;
    }

    private static async Task CompleteWithRecoveryCodeAsync(SessionClient browser, TestUser user)
    {
        var verify = await browser.PostWithCookiesAsync(IdentityApiRoutes.MfaVerify, new { recoveryCode = user.RecoveryCodes.Dequeue() });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        browser.ApplySetCookieHeaders(verify);
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(SessionClient browser, string email)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["email"] = email,
                ["password"] = Password,
                ["returnUrl"] = IdentityApiRoutes.OidcAuthorize
            })
        };
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"as-login-{Guid.NewGuid():N}");
        var response = await browser.InnerClient.SendAsync(request);
        browser.ApplySetCookieHeaders(response);
        return response;
    }

    /// <summary>Only the IdentityService sign-in cookie and the device cookie, as on the account pages.</summary>
    private static async Task<HttpResponseMessage> SendCookieOnlyAsync(SessionClient browser, HttpMethod method, string url, string? csrf, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        var cookies = new[] { "hishop_auth", KnownDeviceRegistry.CookieName }
            .Select(name => (name, value: browser.GetCookieValue(name)))
            .Where(cookie => !string.IsNullOrEmpty(cookie.value))
            .Select(cookie => $"{cookie.name}={cookie.value}");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        if (csrf is not null)
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf);
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"as-cookie-{Guid.NewGuid():N}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await browser.InnerClient.SendAsync(request);
    }

    private static string ExtractPageCsrf(string html)
    {
        var match = Regex.Match(html, "data-csrf-token=\"([^\"]+)\"");
        Assert.True(match.Success);
        return System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    /// <summary>RFC 6238 code for the current 30-second step (SHA-1, 6 digits), as an authenticator app shows it.</summary>
    private static string CurrentTotp(string base32Secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var character in base32Secret.TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | alphabet.IndexOf(character);
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)((buffer >> bits) & 0xff));
            }
        }
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counter);
        using var hmac = new HMACSHA1(bytes.ToArray());
        var hash = hmac.ComputeHash(counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    private async Task<Guid> FirstPasskeyIdAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var key = userId.ToString();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().PasskeyCredentials.AsNoTracking()
            .Where(item => item.UserId == key).OrderBy(item => item.CreatedAt).Select(item => item.Id).FirstAsync();
    }

    private async Task<int> CountPasskeysAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var key = userId.ToString();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().PasskeyCredentials.CountAsync(item => item.UserId == key);
    }

    private async Task<bool> HasMfaRowAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().UserMfas.AnyAsync(item => item.UserId == userId);
    }

    private async Task<User> LoadUserAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Users.AsNoTracking().SingleAsync(item => item.Id == userId);
    }

    private async Task SetTwoFactorAsync(Guid userId, bool enabled)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        (await db.Users.SingleAsync(item => item.Id == userId)).TwoFactorEnabled = enabled;
        await db.SaveChangesAsync();
    }

    private async Task SetPreferredLanguageAsync(Guid userId, string language)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        (await db.Users.SingleAsync(item => item.Id == userId)).PreferredLanguage = language;
        await db.SaveChangesAsync();
    }

    private async Task<bool> AuditedAsync(string action, string resourceId)
    {
        // The PHI audit sink is asynchronous in some configurations; give it a moment.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            if (await db.AuditLogs.AsNoTracking().AnyAsync(item => item.Action == action && item.ResourceId == resourceId))
                return true;
            await Task.Delay(100);
        }
        return false;
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("errorCode", out var code) ? code.GetString() : null;
}
