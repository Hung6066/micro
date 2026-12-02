using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using His.Hope.AspNetCore.Authentication;
using His.Hope.AspNetCore.Authentication.Revocation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace His.Hope.AspNetCore.Tests;

// One class: the revocation counters are process-wide and these tests read them.
public sealed class TokenRevocationValidatorTests : IDisposable
{
    private static readonly DateTimeOffset IssuedAt = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static readonly Guid UserId = Guid.Parse("6b0f3c1e-9f62-4d0a-8f7e-0c1d2e3f4a5b");
    private static readonly Guid DeviceId = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");

    private readonly FakeStore _store = new();
    private readonly FakeTime _time = new(IssuedAt.AddMinutes(5));
    private readonly MeterListener _listener = new();
    private readonly List<(string Instrument, long Value, string? Reason)> _measurements = [];

    public TokenRevocationValidatorTests()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == TokenRevocationValidator.MeterName)
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            string? reason = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "reason")
                    reason = tag.Value as string;
            }

            lock (_measurements)
                _measurements.Add((instrument.Name, value, reason));
        });
        _listener.Start();
    }

    public void Dispose() => _listener.Dispose();

    [Fact]
    public async Task Disabled_check_allows_without_reading_the_store()
    {
        _store.State = new TokenRevocationState(true, null, null);
        var validator = CreateValidator(options => options.Enabled = false);

        var decision = await validator.CheckAsync(Principal());

        decision.Should().Be(TokenRevocationDecision.Allowed);
        _store.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Token_without_revocation_state_is_allowed()
    {
        var decision = await CreateValidator().CheckAsync(Principal());

        decision.Rejected.Should().BeFalse();
        _store.Calls.Should().Be(1);
        _store.LastQuery.Should().Be(new TokenRevocationQuery(UserId.ToString(), "jti-1", DeviceId));
    }

    [Fact]
    public async Task Blacklisted_jti_is_rejected_and_counted()
    {
        _store.State = new TokenRevocationState(true, null, null);

        var decision = await CreateValidator().CheckAsync(Principal());

        decision.Should().Be(TokenRevocationDecision.Reject(TokenRevocationReasons.TokenId));
        Measured("identity_revocation_rejections_total", TokenRevocationReasons.TokenId).Should().Be(1);
    }

    [Theory]
    [InlineData(0, true)]          // revoked in the same second the token was issued
    [InlineData(0.9, true)]        // fractional revocation time within the iat second
    [InlineData(60, true)]         // revoked after issue
    [InlineData(-1, false)]        // revoked one second before issue: the token is newer
    public async Task User_revocation_applies_when_revoked_at_or_after_iat(double revokedOffsetSeconds, bool rejected)
    {
        _store.State = new TokenRevocationState(false, IssuedAt.AddSeconds(revokedOffsetSeconds), null);

        var decision = await CreateValidator().CheckAsync(Principal());

        decision.Rejected.Should().Be(rejected);
        if (rejected)
            decision.Reason.Should().Be(TokenRevocationReasons.User);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(-1, false)]
    public async Task Device_sign_out_applies_when_signed_out_at_or_after_iat(int signedOutOffsetSeconds, bool rejected)
    {
        _store.State = new TokenRevocationState(false, null, IssuedAt.AddSeconds(signedOutOffsetSeconds));

        var decision = await CreateValidator().CheckAsync(Principal());

        decision.Rejected.Should().Be(rejected);
        if (rejected)
            decision.Reason.Should().Be(TokenRevocationReasons.Device);
    }

    [Fact]
    public async Task Token_without_device_claim_does_not_ask_for_a_device()
    {
        await CreateValidator().CheckAsync(Principal(device: false));

        _store.LastQuery!.KnownDeviceId.Should().BeNull();
    }

    [Fact]
    public async Task Token_without_iat_counts_as_revoked_once_a_revocation_exists()
    {
        _store.State = new TokenRevocationState(false, IssuedAt.AddDays(-3), null);

        var decision = await CreateValidator().CheckAsync(Principal(iat: false));

        decision.Should().Be(TokenRevocationDecision.Reject(TokenRevocationReasons.User));
    }

    [Fact]
    public async Task Auth_time_is_used_when_iat_is_missing()
    {
        _store.State = new TokenRevocationState(false, IssuedAt.AddSeconds(-1), null);
        var principal = Principal(iat: false, extra: new Claim("auth_time", IssuedAt.ToUnixTimeSeconds().ToString()));

        var decision = await CreateValidator().CheckAsync(principal);

        decision.Rejected.Should().BeFalse();
    }

    [Fact]
    public async Task Subject_is_canonicalised_to_the_form_IdentityService_writes()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", UserId.ToString().ToUpperInvariant()), Iat()], "Bearer"));

        await CreateValidator().CheckAsync(principal);

        _store.LastQuery!.Subject.Should().Be(UserId.ToString());
    }

    [Fact]
    public async Task Name_identifier_is_used_when_sub_was_mapped_away()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, UserId.ToString()), Iat()], "Bearer"));

        await CreateValidator().CheckAsync(principal);

        _store.LastQuery!.Subject.Should().Be(UserId.ToString());
    }

    [Fact]
    public async Task Decisions_are_cached_per_token_including_negative_results()
    {
        var validator = CreateValidator(options => options.CacheSeconds = 5);

        await validator.CheckAsync(Principal());
        _store.State = new TokenRevocationState(true, null, null);
        var cached = await validator.CheckAsync(Principal());

        cached.Rejected.Should().BeFalse("the allowed decision is reused within the cache window");
        _store.Calls.Should().Be(1);

        _time.Advance(TimeSpan.FromSeconds(5));
        var refreshed = await validator.CheckAsync(Principal());

        refreshed.Should().Be(TokenRevocationDecision.Reject(TokenRevocationReasons.TokenId));
        _store.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Cache_key_separates_tokens()
    {
        var validator = CreateValidator();

        await validator.CheckAsync(Principal(jti: "a"));
        await validator.CheckAsync(Principal(jti: "b"));

        _store.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Cache_seconds_zero_reads_every_time()
    {
        var validator = CreateValidator(options => options.CacheSeconds = 0);

        await validator.CheckAsync(Principal());
        await validator.CheckAsync(Principal());

        _store.Calls.Should().Be(2);
    }

    [Fact]
    public async Task Rejections_are_cached_and_counted_per_request()
    {
        _store.State = new TokenRevocationState(false, IssuedAt, null);
        var validator = CreateValidator();

        (await validator.CheckAsync(Principal())).Rejected.Should().BeTrue();
        (await validator.CheckAsync(Principal())).Rejected.Should().BeTrue();

        _store.Calls.Should().Be(1);
        Measured("identity_revocation_rejections_total", TokenRevocationReasons.User).Should().Be(2);
    }

    [Fact]
    public async Task Store_failure_fails_open_by_default_and_is_counted()
    {
        _store.Failure = new InvalidOperationException("NOPERM");
        var logger = new CountingLogger();
        var validator = CreateValidator(logger: logger);

        var decision = await validator.CheckAsync(Principal());

        decision.Should().Be(TokenRevocationDecision.Allowed);
        Measured("identity_revocation_check_failures_total").Should().Be(1);
        logger.Warnings.Should().Be(1);
    }

    [Fact]
    public async Task Store_failure_fails_closed_when_configured()
    {
        _store.Failure = new TimeoutException();
        var validator = CreateValidator(options => options.FailMode = TokenRevocationFailMode.Closed);

        var decision = await validator.CheckAsync(Principal());

        decision.Should().Be(TokenRevocationDecision.Reject(TokenRevocationReasons.CheckFailed));
        Measured("identity_revocation_check_failures_total").Should().Be(1);
        Measured("identity_revocation_rejections_total", TokenRevocationReasons.CheckFailed).Should().Be(1);
    }

    [Fact]
    public async Task Failure_warnings_are_rate_limited()
    {
        _store.Failure = new TimeoutException();
        var logger = new CountingLogger();
        var validator = CreateValidator(options =>
        {
            options.CacheSeconds = 0;
            options.FailureLogIntervalSeconds = 60;
        }, logger);

        for (var i = 0; i < 5; i++)
            await validator.CheckAsync(Principal());
        _time.Advance(TimeSpan.FromSeconds(61));
        await validator.CheckAsync(Principal());

        Measured("identity_revocation_check_failures_total").Should().Be(6);
        logger.Warnings.Should().Be(2);
    }

    [Fact]
    public async Task Missing_store_is_treated_as_a_store_failure()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var validator = new TokenRevocationValidator(
            new StaticOptions(new TokenRevocationOptions { Enabled = true, FailMode = TokenRevocationFailMode.Closed }),
            services, NullLogger<TokenRevocationValidator>.Instance, _time);

        var decision = await validator.CheckAsync(Principal());

        decision.Should().Be(TokenRevocationDecision.Reject(TokenRevocationReasons.CheckFailed));
    }

    [Fact]
    public async Task Token_without_subject_jti_or_device_is_not_looked_up()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([Iat()], "Bearer"));

        (await CreateValidator().CheckAsync(principal)).Rejected.Should().BeFalse();
        _store.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Jwt_bearer_pipeline_answers_a_revoked_token_with_token_revoked_challenge()
    {
        const string key = "revocation-test-signing-key-32-bytes-long!";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = key,
            ["Jwt:Issuer"] = "test-issuer",
            ["Jwt:Audience"] = "test-audience",
            ["Authentication:Revocation:Enabled"] = "true"
        });
        builder.Services.AddSingleton<ITokenRevocationStore>(_store);
        JwtAuthenticationExtensions.AddHisHopeJwtAuthentication(builder.Services, builder.Configuration);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/secure", () => Results.Ok()).RequireAuthorization();
        await app.StartAsync();
        var client = app.GetTestClient();

        var handler = new JsonWebTokenHandler();
        string Token(string jti) => handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "test-issuer",
            Audience = "test-audience",
            Subject = new ClaimsIdentity([new Claim("sub", UserId.ToString()), new Claim("jti", jti)]),
            IssuedAt = DateTime.UtcNow,
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256)
        });

        using var allowedRequest = new HttpRequestMessage(HttpMethod.Get, "/secure");
        allowedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token("live"));
        (await client.SendAsync(allowedRequest)).StatusCode.Should().Be(HttpStatusCode.OK);

        _store.State = new TokenRevocationState(true, null, null);
        using var revokedRequest = new HttpRequestMessage(HttpMethod.Get, "/secure");
        revokedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token("revoked"));
        var response = await client.SendAsync(revokedRequest);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var challenge = response.Headers.WwwAuthenticate.ToString();
        challenge.Should().Contain("error=\"invalid_token\"");
        challenge.Should().Contain("error_description=\"token_revoked\"");
    }

    private TokenRevocationValidator CreateValidator(
        Action<TokenRevocationOptions>? configure = null,
        ILogger<TokenRevocationValidator>? logger = null)
    {
        var options = new TokenRevocationOptions { Enabled = true };
        configure?.Invoke(options);
        var services = new ServiceCollection().AddSingleton<ITokenRevocationStore>(_store).BuildServiceProvider();
        return new TokenRevocationValidator(
            new StaticOptions(options), services, logger ?? NullLogger<TokenRevocationValidator>.Instance, _time);
    }

    private static Claim Iat() => new("iat", IssuedAt.ToUnixTimeSeconds().ToString());

    private static ClaimsPrincipal Principal(
        string jti = "jti-1", bool device = true, bool iat = true, Claim? extra = null)
    {
        var claims = new List<Claim> { new("sub", UserId.ToString()), new("jti", jti) };
        if (iat)
            claims.Add(Iat());
        if (device)
            claims.Add(new Claim("known_device_id", DeviceId.ToString()));
        if (extra is not null)
            claims.Add(extra);
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private long Measured(string instrument, string? reason = null)
    {
        lock (_measurements)
        {
            return _measurements
                .Where(m => m.Instrument == instrument && (reason is null || m.Reason == reason))
                .Sum(m => m.Value);
        }
    }

    private sealed class FakeStore : ITokenRevocationStore
    {
        public TokenRevocationState State { get; set; } = TokenRevocationState.None;
        public Exception? Failure { get; set; }
        public int Calls { get; private set; }
        public TokenRevocationQuery? LastQuery { get; private set; }

        public Task<TokenRevocationState> ReadAsync(TokenRevocationQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            LastQuery = query;
            return Failure is null ? Task.FromResult(State) : Task.FromException<TokenRevocationState>(Failure);
        }
    }

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class StaticOptions(TokenRevocationOptions value) : IOptionsMonitor<TokenRevocationOptions>
    {
        public TokenRevocationOptions CurrentValue => value;
        public TokenRevocationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<TokenRevocationOptions, string?> listener) => null;
    }

    private sealed class CountingLogger : ILogger<TokenRevocationValidator>
    {
        public int Warnings { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning && exception is not null)
                Warnings++;
        }
    }
}
