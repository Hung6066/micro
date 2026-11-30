using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using His.Hope.IdentityService.Api.Risk;
using His.Hope.IdentityService.Application.Assurance;
using His.Hope.IdentityService.Application.Risk;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Testing;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Zero Trust 3.5 R1: the sign-in risk band in the assurance policy. The Testing host skips the
/// assurance checks but runs the risk part, so these tests go through the real middleware.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class RiskPolicyEnforcementTests(IdentityServiceTestFixture fixture)
{
    private static readonly object InvalidClient = new
    {
        clientId = "risk-policy-client",
        displayName = "Risk policy probe",
        clientType = "Public",
        grantTypes = new[] { "authorization_code" },
        redirectUris = new[] { "https://app.example/callback" },
        scopes = new[] { "openid" }
    };

    [Fact]
    public async Task Medium_risk_session_gets_step_up_on_admin_write_in_enforce_and_is_allowed_in_report()
    {
        var admin = await AdminAsync();
        await ResetAdminRiskStateAsync(admin.Id);
        var store = fixture.Services.GetRequiredService<ISessionRiskStore>();
        var started = await StartAsync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // Report (the default): the sign-in hook scores the session medium, the write goes through
        // to the endpoint (400 for the invalid body) and the would-step-up event names the journey.
        var reportSession = now - 60;
        Assert.Equal(RiskBands.Medium, (await ScoreSignInAsync(admin, reportSession, failedPasswords: 1)).Band);
        using (Mode("Report"))
        {
            var allowed = await PostAdminWriteAsync(reportSession);
            Assert.Equal(HttpStatusCode.BadRequest, allowed.StatusCode);
        }
        var wouldStepUp = Assert.Single(await PolicyEventsAsync(admin.Id, RiskEventTypes.WouldStepUp, started));
        var wouldDetails = RiskEventDetails.TryParse(wouldStepUp.Details)!;
        Assert.Equal("admin-write", wouldDetails.Policy!.Journey);
        Assert.Equal(RiskPolicyActions.StepUp, wouldDetails.Policy.Action);
        Assert.Equal("report", wouldDetails.Policy.Mode);
        Assert.False(wouldDetails.Policy.Enforced);
        Assert.Equal("report_only", wouldDetails.Outcome);
        Assert.Null(await store.GetStepUpDemandAsync(admin.Id)); // Report demands nothing

        // Enforce: the same kind of session is refused with the existing step-up contract.
        var enforceSession = now - 40;
        await ScoreSignInAsync(admin, enforceSession, failedPasswords: 1);
        using (Mode("Enforce"))
        {
            var refused = await PostAdminWriteAsync(enforceSession);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            var text = await refused.Content.ReadAsStringAsync();
            using var body = JsonDocument.Parse(text);
            Assert.Equal("step_up_required", body.RootElement.GetProperty("errorCode").GetString());
            Assert.Equal("Step-up authentication required", body.RootElement.GetProperty("title").GetString());
            Assert.Equal("admin-write", body.RootElement.GetProperty("journey").GetString());
            // The score, band and reasons stay on the server.
            Assert.DoesNotContain("medium", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("score", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(RiskReasonCodes.UnfamiliarDevice, text, StringComparison.OrdinalIgnoreCase);

            // A retry is refused again; the event is written once per session and journey.
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAdminWriteAsync(enforceSession)).StatusCode);

            var stepUp = Assert.Single(await PolicyEventsAsync(admin.Id, RiskPolicyEventTypes.StepUpRequired, started));
            var details = RiskEventDetails.TryParse(stepUp.Details)!;
            Assert.Equal("admin-write", details.Policy!.Journey);
            Assert.Equal(RiskPolicyActions.StepUp, details.Policy.Action);
            Assert.Equal("enforce", details.Policy.Mode);
            Assert.True(details.Policy.Enforced);
            Assert.Equal(RiskBands.Medium, details.Risk.Band);
            Assert.Contains(details.Risk.Reasons, reason => reason.Code == RiskReasonCodes.UnfamiliarDevice);
            Assert.Equal("warning", stepUp.Severity);
            await using (var scope = fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
                Assert.True(await db.SecuritySignalOutbox.AnyAsync(item =>
                    item.Subject == admin.Id.ToString() && item.EventType == RiskPolicyEventTypes.StepUpRequired));
            }

            // The step-up: a sign-in with MFA after the demand. It is still medium, and is let through.
            var demandedAt = await store.GetStepUpDemandAsync(admin.Id);
            Assert.NotNull(demandedAt);
            var steppedUpSession = demandedAt!.Value + 1;
            Assert.Equal(RiskBands.Medium, (await ScoreSignInAsync(admin, steppedUpSession, failedPasswords: 1)).Band);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAdminWriteAsync(steppedUpSession)).StatusCode);
            // The session that was challenged stays challenged.
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAdminWriteAsync(enforceSession)).StatusCode);

            // A read on the same routes is never touched.
            using var reader = fixture.CreateSessionClient();
            reader.SetBearerToken(await fixture.CreateFreshMfaAdminTokenAsync(authTime: enforceSession));
            Assert.Equal(HttpStatusCode.OK, (await reader.GetWithCookiesAsync($"{IdentityApiRoutes.AdminClients}/scopes")).StatusCode);
        }

        // Off: nothing is looked up or refused.
        using (Mode("Off"))
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAdminWriteAsync(enforceSession)).StatusCode);
    }

    [Fact]
    public async Task High_risk_session_is_denied_in_enforce_and_only_reported_in_report()
    {
        var admin = await AdminAsync();
        await ResetAdminRiskStateAsync(admin.Id);
        var started = await StartAsync();
        var session = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 90;
        Assert.Equal(RiskBands.High, (await ScoreSignInAsync(admin, session, failedPasswords: 4)).Band);

        using (Mode("Report"))
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAdminWriteAsync(session)).StatusCode);
        var wouldDeny = Assert.Single(await PolicyEventsAsync(admin.Id, RiskEventTypes.WouldDeny, started));
        Assert.Equal("admin-write", RiskEventDetails.TryParse(wouldDeny.Details)!.Policy!.Journey);

        using (Mode("Enforce"))
        {
            var refused = await PostAdminWriteAsync(session);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("risk_policy_denied", body.GetProperty("errorCode").GetString());
            Assert.Equal("admin-write", body.GetProperty("journey").GetString());
        }
        var denied = Assert.Single(await PolicyEventsAsync(admin.Id, RiskPolicyEventTypes.Denied, started));
        var details = RiskEventDetails.TryParse(denied.Details)!;
        Assert.Equal(RiskPolicyActions.Deny, details.Policy!.Action);
        Assert.Equal(RiskBands.High, details.Risk.Band);
        Assert.Equal("enforced", details.Outcome);
    }

    [Fact]
    public async Task Break_glass_high_risk_deny_is_lifted_by_a_fresh_passkey_and_recorded()
    {
        var admin = await AdminAsync();
        await ResetAdminRiskStateAsync(admin.Id);
        var gate = fixture.Services.GetRequiredService<RiskPolicyGate>();
        var policy = fixture.Services.GetRequiredService<AssurancePolicyService>();
        var journey = policy.FindJourney("break-glass")!;
        var started = await StartAsync();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        using var _ = Mode("Enforce");

        // One-time code only: denied.
        var codeSession = now - 120;
        Assert.Equal(RiskBands.High, (await ScoreSignInAsync(admin, codeSession, failedPasswords: 4)).Band);
        var codeContext = Context(admin.Id, codeSession, "pwd", "mfa");
        var codeInput = await gate.ResolveAsync(codeContext, journey);
        Assert.False(codeInput.PasskeyOverride);
        var codeDecision = policy.EvaluateJourney(codeContext.User, "break-glass", isBreakGlass: true,
            codeInput.Band, codeInput.Mode, codeInput.StepUpCompleted, codeInput.PasskeyOverride);
        Assert.False(codeDecision.Allowed);
        Assert.Equal(AssuranceRiskOutcome.DenyReason, codeDecision.Reason);
        await gate.RecordAsync(codeContext, codeDecision, codeInput);
        Assert.Single(await PolicyEventsAsync(admin.Id, RiskPolicyEventTypes.Denied, started));

        // Fresh passkey sign-in: allowed, and the override is a security event of its own.
        var passkeySession = now - 30;
        await SaveRiskAsync(admin.Id, passkeySession, new SessionRisk(60, RiskBands.High,
            [new RiskEventReason(RiskReasonCodes.RefreshTokenReuse, 60)], DateTimeOffset.UtcNow));
        var passkeyContext = Context(admin.Id, passkeySession, "passkey");
        var passkeyInput = await gate.ResolveAsync(passkeyContext, journey);
        Assert.True(passkeyInput.PasskeyOverride);
        var passkeyDecision = policy.EvaluateJourney(passkeyContext.User, "break-glass", isBreakGlass: true,
            passkeyInput.Band, passkeyInput.Mode, passkeyInput.StepUpCompleted, passkeyInput.PasskeyOverride);
        Assert.True(passkeyDecision.Allowed);
        Assert.Equal(RiskPolicyWaivers.PasskeyOverride, passkeyDecision.Risk!.Waiver);
        await gate.RecordAsync(passkeyContext, passkeyDecision, passkeyInput);
        var lifted = Assert.Single(await PolicyEventsAsync(admin.Id, RiskPolicyEventTypes.PasskeyOverride, started));
        var details = RiskEventDetails.TryParse(lifted.Details)!;
        Assert.Equal("break-glass", details.Policy!.Journey);
        Assert.Equal(RiskPolicyWaivers.PasskeyOverride, details.Policy.Waiver);
        Assert.False(details.Policy.Enforced);

        // The same passkey session does not lift the deny on admin-write.
        var adminWrite = await gate.ResolveAsync(passkeyContext, policy.FindJourney("admin-write"));
        Assert.False(adminWrite.PasskeyOverride);

        // A passkey sign-in older than the override window does not count.
        var stale = now - 16 * 60;
        await SaveRiskAsync(admin.Id, stale, new SessionRisk(60, RiskBands.High, [], DateTimeOffset.UtcNow));
        Assert.False((await gate.ResolveAsync(Context(admin.Id, stale, "passkey"), journey)).PasskeyOverride);
    }

    [Fact]
    public async Task Lookup_failure_fails_open_and_records_that_the_policy_was_not_evaluated()
    {
        var admin = await AdminAsync();
        var policy = fixture.Services.GetRequiredService<AssurancePolicyService>();
        var gate = new RiskPolicyGate(
            new ThrowingSessionRiskStore(),
            fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            fixture.Services.GetRequiredService<IConfiguration>(),
            TimeProvider.System,
            NullLogger<RiskPolicyGate>.Instance);
        var started = await StartAsync();
        var context = Context(admin.Id, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 150, "pwd", "mfa");

        using var _ = Mode("Enforce");
        var input = await gate.ResolveAsync(context, policy.FindJourney("admin-write"));
        Assert.Equal(RiskPolicyGate.LookupFailed, input.NotEvaluatedReason);
        Assert.Null(input.Band);

        var decision = policy.EvaluateJourney(context.User, "admin-write", false,
            input.Band, input.Mode, input.StepUpCompleted, input.PasskeyOverride);
        Assert.True(decision.Allowed);
        Assert.Null(decision.Risk);

        await gate.RecordAsync(context, decision, input);
        var notEvaluated = Assert.Single(await PolicyEventsAsync(admin.Id, RiskPolicyEventTypes.NotEvaluated, started));
        Assert.Contains("\"journey\":\"admin-write\"", notEvaluated.Details);
        Assert.Contains("\"reason\":\"lookup_failed\"", notEvaluated.Details);
        Assert.Contains("\"mode\":\"enforce\"", notEvaluated.Details);
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.True(await db.SecuritySignalOutbox.AnyAsync(item =>
            item.Subject == admin.Id.ToString() && item.EventType == RiskPolicyEventTypes.NotEvaluated));

        // A journey without the risk fields never touches the store.
        var clinical = await gate.ResolveAsync(context, policy.FindJourney("clinical-read"));
        Assert.Null(clinical.NotEvaluatedReason);
        Assert.Null(clinical.UserId);
    }

    [Fact]
    public async Task Scorer_failure_marks_the_session_and_the_policy_allows_it()
    {
        var admin = await AdminAsync();
        await ResetAdminRiskStateAsync(admin.Id);
        var store = fixture.Services.GetRequiredService<ISessionRiskStore>();
        var session = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 180;
        var recorder = new SignInRiskRecorder(
            new RiskScorer(new RiskScoringOptions()),
            new ThrowingSignalStore(),
            fixture.Services.GetRequiredService<IConnectionMultiplexer>(),
            fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new RiskScoringOptions()),
            TimeProvider.System,
            NullLogger<SignInRiskRecorder>.Instance,
            store,
            fixture.Services.GetRequiredService<IConfiguration>());

        await recorder.RecordAsync(new SignInRiskOrigin(null, "risk-policy-test"), admin,
            new(RiskEventTypes.LoginSuccess, ["pwd", "mfa"], AuthTime: session));
        Assert.True((await store.GetAsync(admin.Id, session))!.Failed);

        var started = await StartAsync();
        using (Mode("Enforce"))
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAdminWriteAsync(session)).StatusCode);
        var notEvaluated = Assert.Single(await PolicyEventsAsync(admin.Id, RiskPolicyEventTypes.NotEvaluated, started));
        Assert.Contains("\"reason\":\"scoring_failed\"", notEvaluated.Details);
    }

    [Fact]
    public async Task Browser_sign_in_keeps_its_risk_result_for_the_session()
    {
        var user = await CreateUserAsync();
        var browser = fixture.CreateSessionClient();
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["email"] = user.Email!,
                ["password"] = IdentityTestCredentials.Password,
                ["returnUrl"] = "/"
            })
        };
        request.Headers.Add("X-RateLimit-Key", $"risk-policy-login-{Guid.NewGuid():N}");
        var response = await browser.InnerClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.DoesNotContain("error=", response.Headers.Location!.OriginalString);

        var multiplexer = fixture.Services.GetRequiredService<IConnectionMultiplexer>();
        var prefix = SessionRiskKeys.Session(user.Id, 0);
        prefix = prefix[..(prefix.LastIndexOf(':') + 1)];
        var keys = new List<RedisKey>();
        await foreach (var key in multiplexer.GetServer(multiplexer.GetEndPoints()[0]).KeysAsync(pattern: prefix + "*"))
            keys.Add(key);
        var sessionKey = Assert.Single(keys).ToString();
        var authTime = long.Parse(sessionKey[prefix.Length..], CultureInfo.InvariantCulture);
        Assert.InRange(authTime, before - 1, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1);

        var risk = (await fixture.Services.GetRequiredService<ISessionRiskStore>().GetAsync(user.Id, authTime))!;
        Assert.False(risk.Failed);
        Assert.Contains(risk.Reasons, reason => reason.Code == RiskReasonCodes.UnfamiliarDevice);
        Assert.True(await multiplexer.GetDatabase().KeyTimeToLiveAsync(sessionKey) is { TotalHours: > 11 and <= 12 });

        // The record is exactly what the sign-in event shows.
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var signIn = await db.SecurityEvents.AsNoTracking()
            .SingleAsync(item => item.UserId == user.Id && item.EventType == RiskEventTypes.LoginSuccess);
        var details = RiskEventDetails.TryParse(signIn.Details)!;
        Assert.Equal(details.Risk.Score, risk.Score);
        Assert.Equal(details.Risk.Band, risk.Band);
    }

    [Fact]
    public async Task Privileged_account_completes_the_step_up_with_a_passkey_when_both_policies_are_enforced()
    {
        var admin = await AdminAsync(); // the configured super admin: a privileged account
        await ResetAdminRiskStateAsync(admin.Id);
        var store = fixture.Services.GetRequiredService<ISessionRiskStore>();
        var configuration = fixture.Services.GetRequiredService<IConfiguration>();
        var passkeyModeKey = His.Hope.IdentityService.Api.Authorization.PrivilegedPasskeyPolicy.ModeKey;
        var previousPasskeyMode = configuration[passkeyModeKey];
        configuration[passkeyModeKey] = "Enforce";
        try
        {
            using var _ = Mode("Enforce");

            // A medium session is challenged.
            var challenged = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 200;
            await ScoreSignInAsync(admin, challenged, failedPasswords: 1);
            var refused = await PostAdminWriteAsync(challenged, "passkey");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("step_up_required", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString());

            // The step-up: a passkey sign-in after the demand, scored by the sign-in hook. Even
            // when it is still medium (40 after the passkey reduction) the admin gets through.
            var steppedUp = (await store.GetStepUpDemandAsync(admin.Id))!.Value + 1;
            admin.LockoutEnd = null;
            await fixture.Services.GetRequiredService<ISignInRiskRecorder>().RecordAsync(
                new SignInRiskOrigin(null, "risk-policy-test"), admin,
                new(RiskEventTypes.LoginSuccess, ["passkey"], FailedPasswordAttempts: 4, FailedMfaAttempts: 0,
                    UnfamiliarDevice: true, AuthTime: steppedUp));
            var risk = (await store.GetAsync(admin.Id, steppedUp))!;
            Assert.Equal(RiskBands.Medium, risk.Band);
            Assert.Contains(risk.Reasons, reason => reason.Code == RiskReasonCodes.Passkey);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAdminWriteAsync(steppedUp, "passkey")).StatusCode);
        }
        finally
        {
            configuration[passkeyModeKey] = previousPasskeyMode;
        }
    }

    [Fact]
    public void Production_configuration_enforces_the_risk_policy()
    {
        var production = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("IdentityService.appsettings.json", optional: false)
            .AddJsonFile("IdentityService.appsettings.Production.json", optional: false)
            .Build();
        Assert.True(RiskPolicyOptions.IsValidMode(production[RiskPolicyOptions.ModeKey]));
        Assert.Equal(RiskPolicyMode.Enforce, RiskPolicyOptions.ResolveMode(production));
        // Without the production overlay the default stays Report.
        var defaults = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("IdentityService.appsettings.json", optional: false)
            .Build();
        Assert.Equal(RiskPolicyMode.Report, RiskPolicyOptions.ResolveMode(defaults));
    }

    private async Task<HttpResponseMessage> PostAdminWriteAsync(long authTime, params string[] methods)
    {
        using var session = fixture.CreateSessionClient();
        session.RateLimitKey = $"risk-policy-{Guid.NewGuid():N}";
        session.SetBearerToken(await fixture.CreateFreshMfaAdminTokenAsync(methods.Length == 0 ? null : methods, authTime));
        return await session.PostWithCookiesAsync(IdentityApiRoutes.AdminClients, InvalidClient);
    }

    /// <summary>Runs the real sign-in hook for a session of the admin: an unfamiliar browser plus failed passwords.</summary>
    private async Task<SessionRisk> ScoreSignInAsync(User admin, long authTime, int failedPasswords)
    {
        admin.LockoutEnd = null; // cleared in the database by ResetAdminRiskStateAsync
        await fixture.Services.GetRequiredService<ISignInRiskRecorder>().RecordAsync(
            new SignInRiskOrigin(null, "risk-policy-test"), admin,
            new(RiskEventTypes.LoginSuccess, ["pwd", "mfa"], FailedPasswordAttempts: failedPasswords,
                FailedMfaAttempts: 0, UnfamiliarDevice: true, AuthTime: authTime));
        return await fixture.Services.GetRequiredService<ISessionRiskStore>().GetAsync(admin.Id, authTime)
            ?? throw new InvalidOperationException("The sign-in hook did not keep the session risk.");
    }

    /// <summary>Start of this test's events; the pause keeps the previous test's events out of the window.</summary>
    private static async Task<DateTime> StartAsync()
    {
        await Task.Delay(20);
        var started = DateTime.UtcNow;
        await Task.Delay(20);
        return started;
    }

    private Task SaveRiskAsync(Guid userId, long authTime, SessionRisk risk) =>
        fixture.Services.GetRequiredService<ISessionRiskStore>().SaveAsync(userId, authTime, risk, TimeSpan.FromMinutes(30));

    private async Task<List<SecurityEvent>> PolicyEventsAsync(Guid userId, string eventType, DateTime since)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var events = await db.SecurityEvents.AsNoTracking()
            .Where(item => item.UserId == userId && item.EventType == eventType && item.Timestamp >= since)
            .ToListAsync();
        // The sign-in preview (R0) writes would-act events without a journey; keep the policy ones.
        return events.Where(item => item.Details is not null && item.Details.Contains("\"policy\":", StringComparison.Ordinal)).ToList();
    }

    private async Task<User> AdminAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<User>>().FindByIdAsync(IdentityTestData.AdminId.ToString())
            ?? throw new InvalidOperationException("The test administrator is missing.");
    }

    /// <summary>Signals other tests may have left on the shared admin: keep the score down to what this test sets.</summary>
    private async Task ResetAdminRiskStateAsync(Guid adminId)
    {
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        await redis.KeyDeleteAsync(RiskSignalKeys.RefreshTokenReuse(adminId));
        await redis.KeyDeleteAsync(SessionRiskKeys.StepUpDemand(adminId));
        await redis.HashSetAsync(RiskSignalKeys.SignInHours(adminId),
            Enumerable.Range(0, 24).Select(hour => new HashEntry(hour, 1)).ToArray());
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await db.Users.Where(item => item.Id == adminId && item.LockoutEnd != null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.LockoutEnd, (DateTime?)null));
    }

    private async Task<User> CreateUserAsync()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new User
        {
            Id = Guid.NewGuid(),
            UserName = $"risk-policy-{suffix}",
            Email = $"risk-policy-{suffix}@example.com",
            FirstName = "Risk",
            LastName = "Policy",
            IsActive = true,
            EmailConfirmed = true,
            CreatedAt = DateTime.UtcNow
        };
        var create = await userManager.CreateAsync(user, IdentityTestCredentials.Password);
        Assert.True(create.Succeeded, string.Join(", ", create.Errors.Select(error => error.Description)));
        return user;
    }

    private static DefaultHttpContext Context(Guid userId, long authTime, params string[] methods)
    {
        var claims = methods.Select(method => new Claim(HisHopeProtocolConstants.Claims.AuthenticationMethod, method))
            .Append(new Claim(ClaimTypes.NameIdentifier, userId.ToString()))
            .Append(new Claim("auth_time", authTime.ToString(CultureInfo.InvariantCulture)));
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/admin/iam/break-glass/requests";
        return context;
    }

    /// <summary>Sets Security:RiskPolicy:Mode on the shared host (read on every request) and restores it.</summary>
    private ModeScope Mode(string mode) => new(fixture.Services.GetRequiredService<IConfiguration>(), mode);

    private sealed class ModeScope : IDisposable
    {
        private readonly IConfiguration configuration;
        private readonly string? previous;

        public ModeScope(IConfiguration configuration, string mode)
        {
            this.configuration = configuration;
            previous = configuration[RiskPolicyOptions.ModeKey];
            configuration[RiskPolicyOptions.ModeKey] = mode;
        }

        public void Dispose() => configuration[RiskPolicyOptions.ModeKey] = previous;
    }

    private sealed class ThrowingSessionRiskStore : ISessionRiskStore
    {
        public Task SaveAsync(Guid userId, long authTime, SessionRisk risk, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
        public Task<SessionRisk?> GetAsync(Guid userId, long authTime, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
        public Task DemandStepUpAsync(Guid userId, long demandedAt, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
        public Task<long?> GetStepUpDemandAsync(Guid userId, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
    }

    private sealed class ThrowingSignalStore : ISignInRiskSignalStore
    {
        public Task<SignInRiskHistory> GetHistoryAsync(Guid userId, string? ipPrefix, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
        public Task RecordSuccessAsync(Guid userId, string? ipPrefix, int localHour, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
        public Task<bool> HasRecentRefreshTokenReuseAsync(Guid userId, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
        public Task RememberPendingPrimaryAsync(string pendingId, int failedPasswordAttempts, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
        public Task<int> TakePendingPrimaryAsync(string pendingId, CancellationToken cancellationToken = default) =>
            throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down");
    }
}
