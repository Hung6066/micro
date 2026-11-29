using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using His.Hope.Bff.Core.Authentication;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Application.DevicePosture;
using His.Hope.IdentityService.Application.OpenShip;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.IdentityService.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>Zero Trust 2.3 (operator devices, signed posture) and 2.2 (privileged_account step-up).</summary>
[Collection("IdentityServiceIntegration")]
public sealed class ZeroTrustDevicePostureTests(IdentityServiceTestFixture fixture)
{
    private const string AdminDevices = IdentityApiRoutes.AdminIam + OperatorDeviceEndpoints.AdminDevicesSegment;
    private readonly string _rateLimitKey = $"device-posture-{Guid.NewGuid():N}";

    [Fact]
    public async Task Enrolment_requires_a_fresh_mfa_step_up_and_lists_the_device_for_its_owner()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = $"laptop-{Guid.NewGuid():N}"[..20];
        var body = new { name, platform = "macos", publicKey = key.ExportSubjectPublicKeyInfoPem() };

        using var passwordOnly = fixture.CreateSessionClient();
        passwordOnly.SetBearerToken(await AdminTokenAsync(["pwd"]));
        var refused = await passwordOnly.PostWithCookiesAsync(OperatorDeviceEndpoints.UserDevicesRoute, body);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("step_up_required", await ErrorCodeAsync(refused));

        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.AnonymousClient.PostAsJsonAsync(OperatorDeviceEndpoints.UserDevicesRoute, body)).StatusCode);

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var deviceId = await EnrollAsync(session, name, "macos", key);
        try
        {
            var duplicate = await session.PostWithCookiesAsync(OperatorDeviceEndpoints.UserDevicesRoute,
                new { name = name + "-2", platform = "macos", publicKey = key.ExportSubjectPublicKeyInfoPem() });
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            Assert.Equal("operator_device_key_in_use", await ErrorCodeAsync(duplicate));
            var badKey = await session.PostWithCookiesAsync(OperatorDeviceEndpoints.UserDevicesRoute,
                new { name = name + "-3", platform = "macos", publicKey = "ssh-ed25519 AAAA" });
            Assert.Equal(HttpStatusCode.BadRequest, badKey.StatusCode);

            var mine = await (await session.GetWithCookiesAsync(OperatorDeviceEndpoints.UserDevicesRoute)).Content.ReadFromJsonAsync<JsonElement>();
            var listed = Assert.Single(mine.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == deviceId);
            Assert.Equal("macos", listed.GetProperty("platform").GetString());
            Assert.StartsWith("SHA256:", listed.GetProperty("fingerprint").GetString());
            Assert.False(listed.GetProperty("freshPass").GetBoolean());

            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            Assert.True(await db.AuditLogs.AsNoTracking().AnyAsync(log =>
                log.Action == "AUTHZ_OPERATOR_DEVICE_ENROLL" && log.ResourceId == deviceId.ToString("D")));
        }
        finally
        {
            await DeleteDevicesAsync(deviceId);
        }
    }

    [Fact]
    public async Task Signed_report_is_accepted_evaluated_and_stored_with_history()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var deviceId = await EnrollAsync(session, $"ws-{Guid.NewGuid():N}"[..16], "linux", key);
        try
        {
            var good = Report.Create(deviceId);
            var accepted = await PostReportAsync(good, Sign(key, good));
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            var result = await accepted.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("pass", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("freshPass").GetBoolean());

            var failing = Report.Create(deviceId) with { Firewall = false, DiskEncryption = false };
            var evaluated = await PostReportAsync(failing, Sign(key, failing));
            Assert.Equal(HttpStatusCode.OK, evaluated.StatusCode);
            var failed = await evaluated.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("fail", failed.GetProperty("status").GetString());
            Assert.Equal(new[] { "disk_encryption_off", "firewall_off" },
                failed.GetProperty("reasons").EnumerateArray().Select(item => item.GetString()!).Order().ToArray());

            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var device = await db.OperatorDevices.AsNoTracking().SingleAsync(item => item.Id == deviceId);
            Assert.Equal("fail", device.PostureStatus);
            Assert.False(device.Firewall);
            Assert.Equal(good.OsVersion, device.OsVersion);
            Assert.NotNull(device.LastReportAt);
            Assert.Equal(2, await db.OperatorDevicePostureReports.CountAsync(item => item.DeviceId == deviceId));
        }
        finally
        {
            await DeleteDevicesAsync(deviceId);
        }
    }

    [Fact]
    public async Task Tampered_stale_replayed_unknown_and_disabled_reports_are_refused_and_change_nothing()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var deviceId = await EnrollAsync(session, $"ws-{Guid.NewGuid():N}"[..16], "windows", key);
        try
        {
            var baseline = Report.Create(deviceId);
            Assert.Equal(HttpStatusCode.OK, (await PostReportAsync(baseline, Sign(key, baseline))).StatusCode);
            var before = await SnapshotAsync(deviceId);

            // Tampered: signed with firewall on, sent with firewall off.
            var signed = Report.Create(deviceId);
            await AssertRejectedAsync(signed with { Firewall = false }, Sign(key, signed));
            // Signed by a key that is not the enrolled one.
            var foreign = Report.Create(deviceId);
            await AssertRejectedAsync(foreign, Sign(otherKey, foreign));
            // Stale timestamp (outside ±5 minutes), correctly signed.
            var stale = Report.Create(deviceId, DateTime.UtcNow.AddMinutes(-6));
            await AssertRejectedAsync(stale, Sign(key, stale));
            var future = Report.Create(deviceId, DateTime.UtcNow.AddMinutes(6));
            await AssertRejectedAsync(future, Sign(key, future));
            // Replayed nonce: the baseline report again.
            await AssertRejectedAsync(baseline, Sign(key, baseline));
            // Unknown device.
            var unknown = Report.Create(Guid.NewGuid());
            await AssertRejectedAsync(unknown, Sign(key, unknown));
            Assert.Equal(before, await SnapshotAsync(deviceId));

            // Disabled device (super admin, audited), then re-enabled.
            var disabled = await session.PostWithCookiesAsync($"{AdminDevices}/{deviceId:D}/disable");
            Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
            var whileDisabled = Report.Create(deviceId);
            await AssertRejectedAsync(whileDisabled, Sign(key, whileDisabled));
            Assert.Equal(before with { IsEnabled = false }, await SnapshotAsync(deviceId));

            Assert.Equal(HttpStatusCode.OK, (await session.PostWithCookiesAsync($"{AdminDevices}/{deviceId:D}/enable")).StatusCode);
            var afterEnable = Report.Create(deviceId);
            Assert.Equal(HttpStatusCode.OK, (await PostReportAsync(afterEnable, Sign(key, afterEnable))).StatusCode);

            var all = await (await session.GetWithCookiesAsync(AdminDevices)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains(all.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == deviceId);

            await using var scope = fixture.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var actions = await db.AuditLogs.AsNoTracking().Where(log => log.ResourceId == deviceId.ToString("D"))
                .Select(log => log.Action).ToListAsync();
            Assert.Contains("AUTHZ_OPERATOR_DEVICE_DISABLE", actions);
            Assert.Contains("AUTHZ_OPERATOR_DEVICE_ENABLE", actions);
        }
        finally
        {
            await DeleteDevicesAsync(deviceId);
        }
    }

    [Fact]
    public async Task Console_access_is_denied_only_in_enforce_and_break_glass_exempts_until_it_ends()
    {
        var (userId, consoleGroup) = await CreatePrivilegedConsoleUserAsync();
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        try
        {
            // Off and Warn: the console groups are kept.
            configuration[OperatorDevicePostureOptions.ModeKey] = "Off";
            Assert.Contains(consoleGroup, (await ResolveAsync(userId)).Groups);
            configuration[OperatorDevicePostureOptions.ModeKey] = "Warn";
            var warn = await ResolveAsync(userId);
            Assert.Contains(consoleGroup, warn.Groups);
            Assert.Null(warn.DeniedReason);
            var warnDecision = await DecideAsync(userId);
            Assert.True(warnDecision.WouldDeny);
            Assert.True(warnDecision.Allowed);

            // Enforce without a device: no groups, reason given.
            configuration[OperatorDevicePostureOptions.ModeKey] = "Enforce";
            var denied = await ResolveAsync(userId);
            Assert.Empty(denied.Groups);
            Assert.Equal(OperatorDevicePostureDecision.NoEnrolledDevice, denied.DeniedReason);

            // A device with a fresh pass restores access; a stale pass does not.
            var deviceId = await AddDeviceAsync(userId, "pass", DateTime.UtcNow);
            Assert.Contains(consoleGroup, (await ResolveAsync(userId)).Groups);
            await SetLastReportAsync(deviceId, DateTime.UtcNow.AddDays(-2));
            Assert.Equal(OperatorDevicePostureDecision.NoPassingFreshDevice, (await ResolveAsync(userId)).DeniedReason);

            // Break-glass exemption (approved zerotrust.device.exempt) until revoked.
            var exemptionId = await AddExemptionAsync(userId);
            var exempt = await ResolveAsync(userId);
            Assert.Contains(consoleGroup, exempt.Groups);
            Assert.True((await DecideAsync(userId)).Exempt);
            await RevokeExemptionAsync(exemptionId);
            Assert.Empty((await ResolveAsync(userId)).Groups);
        }
        finally
        {
            configuration[OperatorDevicePostureOptions.ModeKey] = null;
            await DeleteDevicesOfAsync(userId);
        }
    }

    [Fact]
    public async Task Sign_in_posture_claim_is_issued_only_in_enforce_with_a_fresh_passing_device()
    {
        var (userId, _) = await CreatePrivilegedConsoleUserAsync();
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        try
        {
            var deviceId = await AddDeviceAsync(userId, "pass", DateTime.UtcNow);
            configuration[OperatorDevicePostureOptions.ModeKey] = "Warn";
            Assert.False(await IssuesPostureClaimAsync(userId));
            configuration[OperatorDevicePostureOptions.ModeKey] = "Off";
            Assert.False(await IssuesPostureClaimAsync(userId));
            configuration[OperatorDevicePostureOptions.ModeKey] = "Enforce";
            Assert.True(await IssuesPostureClaimAsync(userId));
            await SetLastReportAsync(deviceId, DateTime.UtcNow.AddDays(-2));
            Assert.False(await IssuesPostureClaimAsync(userId));
        }
        finally
        {
            configuration[OperatorDevicePostureOptions.ModeKey] = null;
            await DeleteDevicesOfAsync(userId);
        }
    }

    [Fact]
    public async Task Scorecard_reports_the_device_metrics_and_the_inventory_lists_operator_devices()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var scorecard = await (await session.GetWithCookiesAsync($"{IdentityApiRoutes.AdminIam}/zero-trust/scorecard"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var metrics = scorecard.GetProperty("metrics").EnumerateArray().ToDictionary(item => item.GetProperty("key").GetString()!);
        foreach (var key in new[] { "privileged_device_coverage", "device_posture_pass_rate", "silent_operator_devices" })
        {
            Assert.True(metrics.ContainsKey(key), key);
            Assert.Equal("devices", metrics[key].GetProperty("pillar").GetString());
        }
        Assert.Equal("%", metrics["privileged_device_coverage"].GetProperty("unit").GetString());
        Assert.Equal("count", metrics["silent_operator_devices"].GetProperty("unit").GetString());

        var inventory = await (await session.GetWithCookiesAsync($"{IdentityApiRoutes.AdminIam}/zero-trust/access-review-inventory"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Array, inventory.GetProperty("operatorDevices").ValueKind);
    }

    [Fact]
    public async Task Privileged_account_claim_requires_a_passkey_step_up_only_in_enforce()
    {
        static HttpContext Context(string mode, params string[] methods)
        {
            var http = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection()
                    .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                        .AddInMemoryCollection(new Dictionary<string, string?> { [PrivilegedPasskeyPolicy.ModeKey] = mode })
                        .Build())
                    .BuildServiceProvider()
            };
            var claims = methods.Select(method => new Claim("amr", method))
                .Append(new Claim(ZeroTrustClaims.PrivilegedAccount, "true"))
                .Append(new Claim("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()));
            http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
            return http;
        }

        Assert.Null(StepUpAuthenticationGuard.RequireFreshMfa(Context("Warn", "pwd", "otp")));
        Assert.NotNull(StepUpAuthenticationGuard.RequireFreshMfa(Context("Enforce", "pwd", "otp")));
        Assert.Null(StepUpAuthenticationGuard.RequireFreshMfa(Context("Enforce", "passkey")));

        // Through the API, for an operations-group member who is not a super admin: an otp
        // step-up is refused in Enforce only when the session carries privileged_account=true.
        var (userId, _) = await CreatePrivilegedConsoleUserAsync();
        using var privileged = fixture.CreateSessionClient();
        privileged.SetBearerToken(await UserTokenAsync(userId, ["pwd", "otp"], privilegedAccount: true));
        using var unmarked = fixture.CreateSessionClient();
        unmarked.SetBearerToken(await UserTokenAsync(userId, ["pwd", "otp"], privilegedAccount: false));
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        try
        {
            configuration[PrivilegedPasskeyPolicy.ModeKey] = "Enforce";
            var refused = await EnrollRawAsync(privileged);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("passkey_step_up_required", await ErrorCodeAsync(refused));
            Assert.Equal(HttpStatusCode.Created, (await EnrollRawAsync(unmarked)).StatusCode);

            configuration[PrivilegedPasskeyPolicy.ModeKey] = "Warn";
            Assert.Equal(HttpStatusCode.Created, (await EnrollRawAsync(privileged)).StatusCode);
        }
        finally
        {
            configuration[PrivilegedPasskeyPolicy.ModeKey] = null;
            await DeleteDevicesOfAsync(userId);
        }

        static async Task<HttpResponseMessage> EnrollRawAsync(SessionClient client)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return await client.PostWithCookiesAsync(OperatorDeviceEndpoints.UserDevicesRoute,
                new { name = $"pk-{Guid.NewGuid():N}"[..12], platform = "linux", publicKey = key.ExportSubjectPublicKeyInfoPem() });
        }
    }

    [Fact]
    public async Task Password_sign_in_marks_an_operations_group_member_as_privileged()
    {
        var email = $"ops-signin-{Guid.NewGuid():N}@example.test";
        const string password = "OpsSignIn!12345";
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var user = new User { UserName = email, Email = email, EmailConfirmed = true, FirstName = "Ops", LastName = "SignIn", IsActive = true };
            Assert.True((await userManager.CreateAsync(user, password)).Succeeded);
            var scopeId = await db.IamScopes.Select(item => item.Id).FirstAsync();
            var group = new IamGroup { Key = $"openship-ops-signin-{Guid.NewGuid():N}", DisplayName = "Ops sign-in", ScopeId = scopeId };
            db.IamGroups.Add(group);
            db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = user.Id });
            await db.SaveChangesAsync();
        }

        using var session = fixture.CreateSessionClient();
        var login = await session.LoginAsync(email, password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionId = session.GetCookieValue(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Cookies.BrowserSession);
        Assert.False(string.IsNullOrWhiteSpace(sessionId));

        var raw = await fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase().StringGetAsync($"session:{sessionId}");
        var sessionData = JsonSerializer.Deserialize<SessionData>(raw.ToString())!;
        await using var verify = fixture.Services.CreateAsyncScope();
        var jwt = verify.ServiceProvider.GetRequiredService<SessionTokenProtector>().Unprotect(sessionData.Jwt);
        var principal = verify.ServiceProvider.GetRequiredService<JwtTokenGenerator>().GetPrincipalFromExpiredToken(jwt)!;
        Assert.Equal("true", principal.FindFirst(ZeroTrustClaims.PrivilegedAccount)?.Value);
    }

    // ── helpers ──────────────────────────────────────────────────────────

    private sealed record Report(
        Guid DeviceId, string Timestamp, string Nonce, string OsVersion, string LastPatchDate,
        bool DiskEncryption, bool ScreenLock, bool Firewall)
    {
        public static Report Create(Guid deviceId, DateTime? at = null) => new(
            deviceId,
            (at ?? DateTime.UtcNow).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_'),
            "10.0.26100",
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            true, true, true);

        /// <summary>The canonical string exactly as docs/security/device-posture-report-format.md describes it.</summary>
        public string Canonical() => string.Join("\n",
            "hishope-device-posture-v1", DeviceId.ToString("D"), Timestamp, Nonce, OsVersion, LastPatchDate,
            DiskEncryption ? "true" : "false", ScreenLock ? "true" : "false", Firewall ? "true" : "false");
    }

    private sealed record DeviceState(bool IsEnabled, string? Status, DateTime? LastReportAt, bool? Firewall, int Reports);

    private static string Sign(ECDsa key, Report report) =>
        Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(report.Canonical()), HashAlgorithmName.SHA256))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<HttpResponseMessage> PostReportAsync(Report report, string signature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, OperatorDeviceEndpoints.ReportsRoute)
        {
            Content = JsonContent.Create(new
            {
                deviceId = report.DeviceId, timestamp = report.Timestamp, nonce = report.Nonce, osVersion = report.OsVersion,
                lastPatchDate = report.LastPatchDate, diskEncryption = report.DiskEncryption, screenLock = report.ScreenLock,
                firewall = report.Firewall
            })
        };
        request.Headers.Add("X-Device-Signature", signature);
        request.Headers.Add("X-RateLimit-Key", _rateLimitKey);
        return await fixture.AnonymousClient.SendAsync(request);
    }

    private async Task AssertRejectedAsync(Report report, string signature)
    {
        var response = await PostReportAsync(report, signature);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("device_report_rejected", await ErrorCodeAsync(response));
    }

    private async Task<DeviceState> SnapshotAsync(Guid deviceId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var device = await db.OperatorDevices.AsNoTracking().SingleAsync(item => item.Id == deviceId);
        return new DeviceState(device.IsEnabled, device.PostureStatus, device.LastReportAt, device.Firewall,
            await db.OperatorDevicePostureReports.CountAsync(item => item.DeviceId == deviceId));
    }

    private static async Task<Guid> EnrollAsync(SessionClient session, string name, string platform, ECDsa key)
    {
        var response = await session.PostWithCookiesAsync(OperatorDeviceEndpoints.UserDevicesRoute,
            new { name, platform, publicKey = key.ExportSubjectPublicKeyInfoPem() });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<(Guid UserId, string ConsoleGroup)> CreatePrivilegedConsoleUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var user = new User
        {
            UserName = $"posture-{suffix}@example.test", Email = $"posture-{suffix}@example.test", FirstName = "Posture", LastName = "Ops",
            EmailConfirmed = true, IsActive = true
        };
        user.NormalizedEmail = user.Email.ToUpperInvariant();
        user.NormalizedUserName = user.UserName.ToUpperInvariant();
        var scopeId = await db.IamScopes.Select(item => item.Id).FirstAsync();
        var ops = new IamGroup { Key = $"openship-ops-posture-{suffix}", DisplayName = "Ops", ScopeId = scopeId };
        var console = new IamGroup { Key = $"openship-console-read-{suffix}", DisplayName = "Console read", ScopeId = scopeId };
        db.Users.Add(user);
        db.IamGroups.AddRange(ops, console);
        db.IamGroupMemberships.AddRange(
            new IamGroupMembership { GroupId = ops.Id, UserId = user.Id },
            new IamGroupMembership { GroupId = console.Id, UserId = user.Id });
        await db.SaveChangesAsync();
        return (user.Id, console.Key);
    }

    private async Task<OpenShipConsoleAccess> ResolveAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOpenShipConsoleAccessResolver>().ResolveAsync(userId, CancellationToken.None);
    }

    private async Task<OperatorDevicePostureDecision> DecideAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOperatorDevicePostureGate>().EvaluateConsoleAccessAsync(userId, CancellationToken.None);
    }

    private async Task<bool> IssuesPostureClaimAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OperatorDevicePostureGate>().ShouldIssueFreshPostureClaimAsync(userId, CancellationToken.None);
    }

    private async Task<Guid> AddDeviceAsync(Guid userId, string status, DateTime lastReportAt)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var id = Guid.NewGuid();
        db.OperatorDevices.Add(new OperatorDevice
        {
            Id = id, OwnerUserId = userId, Name = "seeded", Platform = "linux", PublicKey = "seeded",
            Fingerprint = $"SHA256:{id:N}", EnrolledAt = DateTime.UtcNow, EnrolledBy = userId, IsEnabled = true,
            PostureStatus = status, PostureReasons = "[]", LastReportAt = lastReportAt
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task SetLastReportAsync(Guid deviceId, DateTime lastReportAt)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OperatorDevices.Where(item => item.Id == deviceId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.LastReportAt, lastReportAt));
    }

    private async Task<Guid> AddExemptionAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var request = new BreakGlassRequest
        {
            Id = Guid.NewGuid(), SubjectUserId = userId, PermissionCode = OperatorDevicePostureOptions.ExemptPermission,
            FacilityId = "facility-a", Reason = "Incident response from a spare laptop", Status = "approved",
            RequestedBy = Guid.NewGuid().ToString(), ApprovedBy = Guid.NewGuid().ToString(),
            RequestedAt = DateTime.UtcNow, ApprovedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        };
        db.BreakGlassRequests.Add(request);
        await db.SaveChangesAsync();
        return request.Id;
    }

    private async Task RevokeExemptionAsync(Guid id)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.BreakGlassRequests.Where(item => item.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Status, "revoked").SetProperty(item => item.RevokedAt, DateTime.UtcNow));
    }

    private async Task DeleteDevicesAsync(params Guid[] ids)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OperatorDevicePostureReports.Where(item => ids.Contains(item.DeviceId)).ExecuteDeleteAsync();
        await db.OperatorDevices.Where(item => ids.Contains(item.Id)).ExecuteDeleteAsync();
    }

    private async Task DeleteDevicesOfAsync(Guid userId)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.OperatorDevices.Where(item => item.OwnerUserId == userId).ExecuteDeleteAsync();
    }

    /// <summary>An admin bearer token with exactly the given authentication methods (fresh auth_time).</summary>
    private async Task<string> AdminTokenAsync(string[] authenticationMethods)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var tokenGenerator = scope.ServiceProvider.GetRequiredService<JwtTokenGenerator>();
        var user = (await userManager.FindByEmailAsync(IdentityTestData.AdminEmail))!;
        var roles = await userManager.GetRolesAsync(user);
        var roleIds = await db.Roles.Where(role => roles.Contains(role.Name!)).Select(role => role.Id).ToListAsync();
        var permissions = await db.RolePermissions.Where(link => roleIds.Contains(link.RoleId))
            .Select(link => link.PermissionCode).Distinct().ToListAsync();
        var userClaims = await userManager.GetClaimsAsync(user);
        var membership = userClaims.First(claim => claim.Type == "tenant_membership").Value;
        var additional = new[]
        {
            new Claim("tenant_membership", membership),
            new Claim("tenant_id", membership),
            new Claim("portal_class", His.Hope.IdentityService.Application.Conglomerate.ConglomerateConstants.PortalClassOperator),
            new Claim("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        return tokenGenerator.GenerateAccessToken(user, roles, permissions, authenticationMethods, additional).token;
    }

    /// <summary>A bearer token for a non-admin user with the given methods and, optionally, privileged_account=true.</summary>
    private async Task<string> UserTokenAsync(Guid userId, string[] authenticationMethods, bool privilegedAccount)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var tokenGenerator = scope.ServiceProvider.GetRequiredService<JwtTokenGenerator>();
        var user = (await userManager.FindByIdAsync(userId.ToString()))!;
        var claims = new List<Claim>
        {
            new("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        if (privilegedAccount)
            claims.Add(new Claim(ZeroTrustClaims.PrivilegedAccount, "true"));
        return tokenGenerator.GenerateAccessToken(user, [], [], authenticationMethods, claims).token;
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("errorCode", out var code) ? code.GetString() : null;
}
