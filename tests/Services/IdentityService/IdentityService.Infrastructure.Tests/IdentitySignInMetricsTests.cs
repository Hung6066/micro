using System.Diagnostics.Metrics;
using FluentAssertions;
using His.Hope.IdentityService.Api.Metrics;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace His.Hope.IdentityService.Infrastructure.Tests;

/// <summary>
/// Interactive sign-in counters on the identity meter: names the Prometheus job keeps
/// (identity_*), low-cardinality labels and the label mappings.
/// </summary>
public sealed class IdentitySignInMetricsTests
{
    private sealed class Recorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly object _gate = new();
        public List<(string Name, long Value, Dictionary<string, string?> Tags)> Measurements { get; } = [];

        public Recorder()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == IdentitySignInMetrics.MeterName)
                    listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                var map = new Dictionary<string, string?>();
                foreach (var tag in tags)
                    map[tag.Key] = tag.Value?.ToString();
                lock (_gate)
                    Measurements.Add((instrument.Name, value, map));
            });
            _listener.Start();
        }

        /// <summary>Measurements of this test only: other tests share the static meter, so match on a marker label.</summary>
        public List<Dictionary<string, string?>> Of(string name, Func<Dictionary<string, string?>, bool> match)
        {
            lock (_gate)
                return Measurements.Where(item => item.Name == name && match(item.Tags)).Select(item => item.Tags).ToList();
        }

        public void Dispose() => _listener.Dispose();
    }

    [Fact]
    public void Every_counter_is_named_for_the_identity_prometheus_job()
    {
        var counters = new Instrument[]
        {
            IdentitySignInMetrics.SignInCompleted, IdentitySignInMetrics.SignInFailed, IdentitySignInMetrics.MfaChallenge,
            IdentitySignInMetrics.DeviceApproval, IdentitySignInMetrics.KnownDevice, IdentitySignInMetrics.NewDeviceNotification,
            IdentitySignInMetrics.StepUpRequired, IdentitySignInMetrics.ClientReauth, IdentitySignInMetrics.RiskDecision,
            IdentitySignInMetrics.AccessGrantExpired, IdentitySignInMetrics.AccessGrantRevoked, IdentitySignInMetrics.DbAccessGrant
        };

        counters.Should().OnlyContain(counter => counter.Name.StartsWith("identity_") && counter.Name.EndsWith("_total"));
        counters.Select(counter => counter.Meter.Name).Should().AllBe("His.Hope.Identity");
    }

    [Fact]
    public void Completed_sign_in_carries_method_second_factor_and_client_tier_only()
    {
        using var recorder = new Recorder();

        IdentitySignInMetrics.RecordSignInCompleted(["pwd"], "otp", "tier2");
        IdentitySignInMetrics.RecordSignInCompleted(["passkey"], null, "default");

        var tier2 = recorder.Of("identity_signin_completed_total", tags => tags["client_tier"] == "tier2" && tags["mfa"] == "otp");
        tier2.Should().Contain(tags => tags["method"] == "password");
        tier2.Should().OnlyContain(tags => tags.Count == 3);
        recorder.Of("identity_signin_completed_total", tags => tags["method"] == "passkey" && tags["mfa"] == "none").Should().NotBeEmpty();
    }

    [Fact]
    public void Failures_challenges_and_device_events_are_counted_with_their_labels()
    {
        using var recorder = new Recorder();

        IdentitySignInMetrics.RecordSignInFailed("mfa", "passkey_required");
        IdentitySignInMetrics.RecordMfaChallenge("mobileApproval", unfamiliarDevice: true);
        IdentitySignInMetrics.RecordDeviceApproval("mismatch");
        IdentitySignInMetrics.CountDeviceApproval("blocked", 42).Should().Be(42);
        IdentitySignInMetrics.RecordKnownDevice("not_me");
        IdentitySignInMetrics.RecordNewDeviceNotification("push", "failed");
        IdentitySignInMetrics.RecordStepUpRequired("passkey_required", "/api/v1/auth/passkeys/{id:guid}");
        IdentitySignInMetrics.RecordClientReauth("warpgate");
        IdentitySignInMetrics.RecordRiskDecision("admin-write", "high", "deny", "enforce");
        IdentitySignInMetrics.RecordAccessGrantRevoked("legacy_cleanup");
        IdentitySignInMetrics.RecordDbAccessGrant("read_masked", "approved");

        recorder.Of("identity_signin_failed_total", tags => tags["stage"] == "mfa" && tags["reason"] == "passkey_required").Should().NotBeEmpty();
        recorder.Of("identity_mfa_challenge_total", tags => tags["preferred"] == "mobileapproval" && tags["unfamiliar_device"] == "true").Should().NotBeEmpty();
        recorder.Of("identity_device_approval_total", tags => tags["outcome"] == "mismatch").Should().NotBeEmpty();
        recorder.Of("identity_device_approval_total", tags => tags["outcome"] == "blocked").Should().NotBeEmpty();
        recorder.Of("identity_known_device_total", tags => tags["event"] == "not_me").Should().NotBeEmpty();
        recorder.Of("identity_new_device_notification_total", tags => tags["channel"] == "push" && tags["outcome"] == "failed").Should().NotBeEmpty();
        recorder.Of("identity_step_up_required_total", tags => tags["journey"] == "/api/v1/auth/passkeys/{id:guid}").Should().NotBeEmpty();
        recorder.Of("identity_client_reauth_total", tags => tags["client_id"] == "warpgate").Should().NotBeEmpty();
        recorder.Of("identity_risk_decision_total", tags => tags["journey"] == "admin-write" && tags["band"] == "high" &&
            tags["decision"] == "deny" && tags["mode"] == "enforce").Should().NotBeEmpty();
        recorder.Of("identity_access_grant_revoked_total", tags => tags["source"] == "legacy_cleanup").Should().NotBeEmpty();
        recorder.Of("identity_db_access_grant_total", tags => tags["level"] == "read_masked" && tags["decision"] == "approved").Should().NotBeEmpty();
    }

    [Fact]
    public void Zero_expired_database_grants_are_not_counted()
    {
        using var recorder = new Recorder();
        IdentitySignInMetrics.RecordDbAccessGrant("zero-marker", "expired", 0);
        recorder.Of("identity_db_access_grant_total", tags => tags["level"] == "zero-marker").Should().BeEmpty();
    }

    [Theory]
    [InlineData(new[] { "pwd" }, "password")]
    [InlineData(new[] { "pwd", "passkey" }, "passkey")]
    [InlineData(new[] { "ldap" }, "ldap")]
    [InlineData(new[] { "saml" }, "saml")]
    [InlineData(new[] { "mtls" }, "mtls")]
    [InlineData(new[] { "Google" }, "external")]
    [InlineData(new string[0], "unknown")]
    public void Primary_method_maps_amr_values_to_a_fixed_vocabulary(string[] methods, string expected) =>
        IdentitySignInMetrics.PrimaryMethod(methods).Should().Be(expected);

    [Theory]
    [InlineData(null, "none")]
    [InlineData("otp", "otp")]
    [InlineData("passkey", "passkey")]
    [InlineData("recovery_code", "recovery_code")]
    [InlineData("device_approval", "device_approval")]
    [InlineData("mobile_approval", "mobile_approval")]
    [InlineData("something-else", "other")]
    public void Second_factor_maps_to_a_fixed_vocabulary(string? method, string expected) =>
        IdentitySignInMetrics.SecondFactor(method).Should().Be(expected);

    [Fact]
    public void Client_tier_is_tier2_only_for_clients_with_a_max_auth_age_policy()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Security:ClientMaxAuthAge:0:ClientId"] = "warpgate",
            ["Security:ClientMaxAuthAge:0:MaxAuthAgeMinutes"] = "30"
        }).Build();

        IdentitySignInMetrics.ClientTier(configuration, "/connect/authorize?client_id=warpgate&scope=openid").Should().Be("tier2");
        IdentitySignInMetrics.ClientTier(configuration, "/connect/authorize?client_id=his-hope-admin").Should().Be("default");
        IdentitySignInMetrics.ClientTier(configuration, "https://admin.example.test/dashboard?client_id=warpgate").Should().Be("default");
        IdentitySignInMetrics.ClientTier(configuration, null).Should().Be("default");
    }

    [Fact]
    public void Label_values_cannot_carry_free_text()
    {
        IdentitySignInMetrics.Label("Someone@Example.com wrote this").Should().Be("someone_example.com_wrote_this");
        IdentitySignInMetrics.Label(new string('x', 200)).Length.Should().Be(48);
        IdentitySignInMetrics.Label(null).Should().Be("unknown");
    }

    [Fact]
    public void Session_revocation_reason_reaches_the_tokens_revoked_counter()
    {
        using var listener = new MeterListener();
        var reasons = new List<string?>();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "identity.tokens.revoked")
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "reason")
                    lock (reasons) reasons.Add(tag.Value?.ToString());
        });
        listener.Start();

        IdentitySloMetrics.RecordTokenRevoked("not_me");

        lock (reasons) reasons.Should().Contain("not_me");
    }
}
