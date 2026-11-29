using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using His.Hope.IdentityService.Application.DevicePosture;
using Microsoft.Extensions.Configuration;

namespace His.Hope.IdentityService.Application.Tests;

public sealed class OperatorDevicePostureTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);

    private static OperatorDevicePostureSignals Healthy(string os = "14.6.1") =>
        new(os, DateOnly.FromDateTime(Now).AddDays(-3), DiskEncryption: true, ScreenLock: true, Firewall: true);

    [Fact]
    public void Healthy_report_passes_without_reasons()
    {
        var result = OperatorDevicePostureEvaluator.Evaluate("macos", Healthy(), new OperatorDevicePostureOptions(), Now);

        result.Status.Should().Be(OperatorDevicePostureEvaluator.Pass);
        result.Reasons.Should().BeEmpty();
    }

    [Fact]
    public void Each_missing_control_fails_with_its_reason()
    {
        var options = new OperatorDevicePostureOptions();
        var signals = Healthy() with { DiskEncryption = false, ScreenLock = false, Firewall = false, LastPatchDate = DateOnly.FromDateTime(Now).AddDays(-31) };

        var result = OperatorDevicePostureEvaluator.Evaluate("linux", signals, options, Now);

        result.Status.Should().Be(OperatorDevicePostureEvaluator.Fail);
        result.Reasons.Should().BeEquivalentTo(
            OperatorDevicePostureEvaluator.DiskEncryptionOff, OperatorDevicePostureEvaluator.ScreenLockOff,
            OperatorDevicePostureEvaluator.FirewallOff, OperatorDevicePostureEvaluator.PatchAgeExceeded);
    }

    [Fact]
    public void Requirements_and_minimum_versions_come_from_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Security:DevicePosture:Mode"] = "enforce",
            ["Security:DevicePosture:MinimumOsVersion:windows"] = "10.0.22631",
            ["Security:DevicePosture:MaxPatchAgeDays"] = "7",
            ["Security:DevicePosture:RequireFirewall"] = "false",
            ["Security:DevicePosture:MaxReportAgeMinutes"] = "60",
        }).Build();
        var options = OperatorDevicePostureOptions.From(configuration);

        options.Mode.Should().Be(OperatorDevicePostureMode.Enforce);
        options.MaxReportAgeMinutes.Should().Be(60);
        OperatorDevicePostureEvaluator.Evaluate("windows", Healthy("10.0.19045") with { Firewall = false }, options, Now)
            .Reasons.Should().Equal(OperatorDevicePostureEvaluator.OsVersionBelowMinimum);
        OperatorDevicePostureEvaluator.Evaluate("windows", Healthy("Windows 11 build 10.0.26100"), options, Now)
            .Status.Should().Be(OperatorDevicePostureEvaluator.Pass);
        OperatorDevicePostureEvaluator.Evaluate("windows", Healthy() with { LastPatchDate = DateOnly.FromDateTime(Now).AddDays(-8), OsVersion = "10.0.26100" }, options, Now)
            .Reasons.Should().Equal(OperatorDevicePostureEvaluator.PatchAgeExceeded);
        // No minimum configured for macOS: the version is not checked.
        OperatorDevicePostureEvaluator.Evaluate("macos", Healthy("1.0"), options, Now).Status.Should().Be(OperatorDevicePostureEvaluator.Pass);
    }

    [Fact]
    public void Unparseable_version_and_future_patch_date_only_warn()
    {
        var options = new OperatorDevicePostureOptions
        {
            MinimumOsVersion = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["linux"] = "6.1" }
        };

        var result = OperatorDevicePostureEvaluator.Evaluate("linux",
            Healthy("rolling") with { LastPatchDate = DateOnly.FromDateTime(Now).AddDays(5) }, options, Now);

        result.Status.Should().Be(OperatorDevicePostureEvaluator.Warn);
        result.Reasons.Should().BeEquivalentTo(OperatorDevicePostureEvaluator.OsVersionUnparseable, OperatorDevicePostureEvaluator.PatchDateInFuture);
    }

    [Theory]
    [InlineData(null, OperatorDevicePostureMode.Warn)]
    [InlineData("", OperatorDevicePostureMode.Warn)]
    [InlineData("bogus", OperatorDevicePostureMode.Warn)]
    [InlineData("7", OperatorDevicePostureMode.Warn)]
    [InlineData("Off", OperatorDevicePostureMode.Off)]
    [InlineData("Enforce", OperatorDevicePostureMode.Enforce)]
    public void Mode_defaults_to_warn(string? value, OperatorDevicePostureMode expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [OperatorDevicePostureOptions.ModeKey] = value }).Build();

        OperatorDevicePostureOptions.ResolveMode(configuration).Should().Be(expected);
    }

    [Fact]
    public void Fresh_pass_requires_a_pass_within_the_maximum_report_age()
    {
        var options = new OperatorDevicePostureOptions { MaxReportAgeMinutes = 60 };

        OperatorDevicePostureEvaluator.IsFreshPass("pass", Now.AddMinutes(-59), options, Now).Should().BeTrue();
        OperatorDevicePostureEvaluator.IsFreshPass("pass", Now.AddMinutes(-61), options, Now).Should().BeFalse();
        OperatorDevicePostureEvaluator.IsFreshPass("warn", Now, options, Now).Should().BeFalse();
        OperatorDevicePostureEvaluator.IsFreshPass(null, null, options, Now).Should().BeFalse();
    }

    [Theory]
    [InlineData(OperatorDevicePostureMode.Off, true, 0, false, true, false, "mode_off")]
    [InlineData(OperatorDevicePostureMode.Warn, false, 0, false, true, false, "not_privileged")]
    [InlineData(OperatorDevicePostureMode.Warn, true, 0, false, true, true, "no_enrolled_device")]
    [InlineData(OperatorDevicePostureMode.Enforce, true, 0, false, false, true, "no_enrolled_device")]
    [InlineData(OperatorDevicePostureMode.Enforce, true, 2, false, false, true, "no_passing_fresh_device")]
    [InlineData(OperatorDevicePostureMode.Enforce, true, 1, true, true, false, "passing_device")]
    [InlineData(OperatorDevicePostureMode.Enforce, false, 0, false, true, false, "not_privileged")]
    public void Decision_only_refuses_in_enforce_mode(
        OperatorDevicePostureMode mode, bool privileged, int devices, bool passing, bool allowed, bool wouldDeny, string reason)
    {
        var decision = OperatorDevicePostureDecision.Decide(mode, privileged, devices, passing, null);

        decision.Allowed.Should().Be(allowed);
        decision.WouldDeny.Should().Be(wouldDeny);
        decision.Reason.Should().Be(reason);
    }

    [Fact]
    public void Break_glass_exemption_allows_a_privileged_user_without_a_passing_device()
    {
        var decision = OperatorDevicePostureDecision.Decide(OperatorDevicePostureMode.Enforce, true, 0, false, Now.AddMinutes(15));

        decision.Allowed.Should().BeTrue();
        decision.Exempt.Should().BeTrue();
        decision.Reason.Should().Be(OperatorDevicePostureDecision.BreakGlassExempt);
        OperatorDevicePostureOptions.ExemptPermission.Should().Be("zerotrust.device.exempt");
    }

    [Fact]
    public void Signature_over_the_documented_canonical_string_verifies_and_any_change_fails()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportSubjectPublicKeyInfoPem();
        OperatorDevicePostureReportFormat.TryNormalizePublicKey(pem, out var spki, out var fingerprint).Should().BeTrue();
        fingerprint.Should().StartWith("SHA256:").And.NotEndWith("=");
        OperatorDevicePostureReportFormat.TryNormalizePublicKey(spki, out var again, out _).Should().BeTrue();
        again.Should().Be(spki);

        var deviceId = Guid.NewGuid();
        // Built by hand from docs/security/device-posture-report-format.md, not from the implementation.
        var documented = string.Join("\n", "hishope-device-posture-v1", deviceId.ToString("D"), "2026-11-29T10:00:00Z",
            "nonce-0123456789abcdef", "14.6.1", "2026-11-20", "true", "true", "false");
        var canonical = OperatorDevicePostureReportFormat.Canonical(deviceId, "2026-11-29T10:00:00Z",
            "nonce-0123456789abcdef", "14.6.1", "2026-11-20", true, true, false);
        canonical.Should().Be(documented);

        var p1363 = Base64Url(key.SignData(Encoding.UTF8.GetBytes(documented), HashAlgorithmName.SHA256));
        var der = Base64Url(key.SignData(Encoding.UTF8.GetBytes(documented), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        OperatorDevicePostureReportFormat.Verify(spki, canonical, p1363).Should().BeTrue();
        OperatorDevicePostureReportFormat.Verify(spki, canonical, der).Should().BeTrue();
        OperatorDevicePostureReportFormat.Verify(spki, canonical.Replace("false", "true"), p1363).Should().BeFalse();
        OperatorDevicePostureReportFormat.Verify(spki, canonical, "not-a-signature").Should().BeFalse();
        OperatorDevicePostureReportFormat.Verify(spki, canonical, null).Should().BeFalse();
    }

    [Fact]
    public void Only_p256_keys_are_accepted()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var rsa = RSA.Create(2048);

        OperatorDevicePostureReportFormat.TryNormalizePublicKey(p384.ExportSubjectPublicKeyInfoPem(), out _, out _).Should().BeFalse();
        OperatorDevicePostureReportFormat.TryNormalizePublicKey(rsa.ExportSubjectPublicKeyInfoPem(), out _, out _).Should().BeFalse();
        OperatorDevicePostureReportFormat.TryNormalizePublicKey("ssh-ed25519 AAAA", out _, out _).Should().BeFalse();
        OperatorDevicePostureReportFormat.TryNormalizePublicKey(null, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Timestamp_and_field_formats_are_strict()
    {
        OperatorDevicePostureReportFormat.TryParseTimestamp("2026-11-29T10:00:00Z", out var parsed).Should().BeTrue();
        parsed.Should().Be(Now);
        parsed.Kind.Should().Be(DateTimeKind.Utc);
        OperatorDevicePostureReportFormat.TryParseTimestamp("2026-11-29T10:00:00+07:00", out _).Should().BeFalse();
        OperatorDevicePostureReportFormat.TryParseTimestamp("2026-11-29T10:00:00.123Z", out _).Should().BeFalse();
        OperatorDevicePostureReportFormat.IsValidNonce("short").Should().BeFalse();
        OperatorDevicePostureReportFormat.IsValidNonce("abc\ndefghijklmnopq").Should().BeFalse();
        OperatorDevicePostureReportFormat.IsValidNonce("abcdefghijklmnopq\n").Should().BeFalse();
        OperatorDevicePostureReportFormat.IsValidOsVersion("14.6.1\n").Should().BeFalse();
        OperatorDevicePostureReportFormat.IsValidOsVersion("14.6\nforged").Should().BeFalse();
        OperatorDevicePostureReportFormat.TryParsePatchDate("2026-11-20", out _).Should().BeTrue();
        OperatorDevicePostureReportFormat.TryParsePatchDate("20/11/2026", out _).Should().BeFalse();
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
