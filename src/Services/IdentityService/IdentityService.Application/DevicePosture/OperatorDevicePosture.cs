using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using His.Hope.SharedKernel.Authorization;
using Microsoft.Extensions.Configuration;

namespace His.Hope.IdentityService.Application.DevicePosture;

/// <summary>Zero Trust 2.3: how operator device posture is used. The default is <see cref="Warn"/>.</summary>
public enum OperatorDevicePostureMode
{
    /// <summary>Reports are still accepted and evaluated; nothing is decided from them.</summary>
    Off,
    /// <summary>Decisions are computed and logged (and counted on the scorecard); nothing is refused.</summary>
    Warn,
    /// <summary>Sign-in adds device_posture_fresh only with a passing device; privileged console access needs one.</summary>
    Enforce
}

/// <summary>Claims issued at sign-in for Zero Trust decisions.</summary>
public static class ZeroTrustClaims
{
    /// <summary>"true" when the account is privileged (configured super admin or an openship-ops-* group member).</summary>
    public const string PrivilegedAccount = "privileged_account";

    /// <summary>"true" when the user had an enabled device with a fresh passing posture report at sign-in (Enforce only).</summary>
    public const string DevicePostureFresh = "device_posture_fresh";
}

/// <summary>Settings under <c>Security:DevicePosture</c>, read on every use so a change applies without a restart.</summary>
public sealed class OperatorDevicePostureOptions
{
    public const string SectionName = "Security:DevicePosture";
    public const string ModeKey = SectionName + ":Mode";

    /// <summary>
    /// An approved, unexpired break-glass request for this permission exempts its subject from the
    /// device posture gate on console access until the request expires.
    /// </summary>
    public const string ExemptPermission = HisHopePermissions.ZeroTrust.DeviceExempt;

    public OperatorDevicePostureMode Mode { get; init; } = OperatorDevicePostureMode.Warn;

    /// <summary>Minimum OS version per platform (windows, macos, linux); a platform without an entry is not checked.</summary>
    public IReadOnlyDictionary<string, string> MinimumOsVersion { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public int MaxPatchAgeDays { get; init; } = 30;
    public bool RequireDiskEncryption { get; init; } = true;
    public bool RequireScreenLock { get; init; } = true;
    public bool RequireFirewall { get; init; } = true;

    /// <summary>A passing report older than this no longer counts as fresh.</summary>
    public int MaxReportAgeMinutes { get; init; } = 1440;

    /// <summary>Accepted reports kept per device.</summary>
    public int HistoryLimit { get; init; } = 100;

    public static OperatorDevicePostureMode ResolveMode(IConfiguration? configuration) =>
        Enum.TryParse<OperatorDevicePostureMode>(configuration?[ModeKey], ignoreCase: true, out var mode) &&
        Enum.IsDefined(mode)
            ? mode
            : OperatorDevicePostureMode.Warn;

    public static OperatorDevicePostureOptions From(IConfiguration? configuration)
    {
        if (configuration is null)
            return new OperatorDevicePostureOptions();
        var section = configuration.GetSection(SectionName);
        var defaults = new OperatorDevicePostureOptions();
        var minimum = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in section.GetSection("MinimumOsVersion").GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(child.Value))
                minimum[child.Key] = child.Value.Trim();
        }

        return new OperatorDevicePostureOptions
        {
            Mode = ResolveMode(configuration),
            MinimumOsVersion = minimum,
            MaxPatchAgeDays = Clamp(section, "MaxPatchAgeDays", defaults.MaxPatchAgeDays, 1, 3650),
            RequireDiskEncryption = Flag(section, "RequireDiskEncryption", defaults.RequireDiskEncryption),
            RequireScreenLock = Flag(section, "RequireScreenLock", defaults.RequireScreenLock),
            RequireFirewall = Flag(section, "RequireFirewall", defaults.RequireFirewall),
            MaxReportAgeMinutes = Clamp(section, "MaxReportAgeMinutes", defaults.MaxReportAgeMinutes, 5, 60 * 24 * 30),
            HistoryLimit = Clamp(section, "HistoryLimit", defaults.HistoryLimit, 1, 10000),
        };
    }

    private static int Clamp(IConfiguration section, string key, int fallback, int min, int max) =>
        int.TryParse(section[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, min, max)
            : fallback;

    private static bool Flag(IConfiguration section, string key, bool fallback) =>
        bool.TryParse(section[key], out var value) ? value : fallback;
}

/// <summary>The signals of one posture report.</summary>
public sealed record OperatorDevicePostureSignals(
    string OsVersion, DateOnly LastPatchDate, bool DiskEncryption, bool ScreenLock, bool Firewall);

/// <param name="Status">pass, warn or fail.</param>
/// <param name="Reasons">Machine-readable reasons, empty for a clean pass.</param>
public sealed record OperatorDevicePostureEvaluation(string Status, IReadOnlyList<string> Reasons);

/// <summary>Turns a posture report into pass / warn / fail from <see cref="OperatorDevicePostureOptions"/>.</summary>
public static class OperatorDevicePostureEvaluator
{
    public const string Pass = "pass";
    public const string Warn = "warn";
    public const string Fail = "fail";

    // Failing reasons.
    public const string OsVersionBelowMinimum = "os_version_below_minimum";
    public const string PatchAgeExceeded = "patch_age_exceeded";
    public const string DiskEncryptionOff = "disk_encryption_off";
    public const string ScreenLockOff = "screen_lock_off";
    public const string FirewallOff = "firewall_off";

    // Warning reasons.
    public const string OsVersionUnparseable = "os_version_unparseable";
    public const string PatchDateInFuture = "patch_date_in_future";

    private static readonly HashSet<string> FailingReasons = new(StringComparer.Ordinal)
    {
        OsVersionBelowMinimum, PatchAgeExceeded, DiskEncryptionOff, ScreenLockOff, FirewallOff
    };

    private static readonly Regex VersionPattern = new(@"[0-9]+(\.[0-9]+){0,3}",RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static OperatorDevicePostureEvaluation Evaluate(
        string platform, OperatorDevicePostureSignals signals, OperatorDevicePostureOptions options, DateTime utcNow)
    {
        var reasons = new List<string>();
        if (options.MinimumOsVersion.TryGetValue(platform, out var minimumText) && !string.IsNullOrWhiteSpace(minimumText))
        {
            var minimum = ParseVersion(minimumText);
            var reported = ParseVersion(signals.OsVersion);
            if (minimum is null || reported is null)
                reasons.Add(OsVersionUnparseable);
            else if (reported < minimum)
                reasons.Add(OsVersionBelowMinimum);
        }

        var today = DateOnly.FromDateTime(utcNow);
        if (signals.LastPatchDate > today.AddDays(1))
            reasons.Add(PatchDateInFuture);
        else if (today.DayNumber - signals.LastPatchDate.DayNumber > options.MaxPatchAgeDays)
            reasons.Add(PatchAgeExceeded);

        if (options.RequireDiskEncryption && !signals.DiskEncryption)
            reasons.Add(DiskEncryptionOff);
        if (options.RequireScreenLock && !signals.ScreenLock)
            reasons.Add(ScreenLockOff);
        if (options.RequireFirewall && !signals.Firewall)
            reasons.Add(FirewallOff);

        var status = reasons.Any(FailingReasons.Contains) ? Fail : reasons.Count > 0 ? Warn : Pass;
        return new OperatorDevicePostureEvaluation(status, reasons);
    }

    /// <summary>A device counts only with a passing report that arrived within the maximum report age.</summary>
    public static bool IsFreshPass(string? status, DateTime? lastReportAt, OperatorDevicePostureOptions options, DateTime utcNow) =>
        string.Equals(status, Pass, StringComparison.Ordinal) &&
        lastReportAt is { } received &&
        received > utcNow.AddMinutes(-options.MaxReportAgeMinutes);

    /// <summary>The first dotted number in the text ("10.0.22631", "macOS 14.6.1", "6.8.0-45-generic").</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var match = VersionPattern.Match(text);
        if (!match.Success)
            return null;
        var value = match.Value.Contains('.') ? match.Value : match.Value + ".0";
        return Version.TryParse(value, out var version) ? version : null;
    }
}

/// <summary>
/// Zero Trust 2.3 decision about a user's devices. <see cref="WouldDeny"/> is the enforcement
/// result; it only refuses anything when <see cref="Mode"/> is <see cref="OperatorDevicePostureMode.Enforce"/>.
/// </summary>
/// <param name="Applies">The user is subject to the rule (privileged, for console access).</param>
/// <param name="Reason">
/// mode_off, not_privileged, passing_device, break_glass_exempt, no_enrolled_device or no_passing_fresh_device.
/// </param>
public sealed record OperatorDevicePostureDecision(
    OperatorDevicePostureMode Mode, bool Applies, bool HasPassingDevice, bool Exempt, string Reason, DateTime? ExemptUntil = null)
{
    public bool WouldDeny => Applies && !HasPassingDevice && !Exempt;
    public bool Allowed => Mode != OperatorDevicePostureMode.Enforce || !WouldDeny;

    public const string ModeOff = "mode_off";
    public const string NotPrivileged = "not_privileged";
    public const string PassingDevice = "passing_device";
    public const string BreakGlassExempt = "break_glass_exempt";
    public const string NoEnrolledDevice = "no_enrolled_device";
    public const string NoPassingFreshDevice = "no_passing_fresh_device";

    public static OperatorDevicePostureDecision Decide(
        OperatorDevicePostureMode mode, bool privileged, int enabledDevices, bool hasPassingDevice, DateTime? exemptUntil)
    {
        if (mode == OperatorDevicePostureMode.Off)
            return new(mode, false, hasPassingDevice, false, ModeOff);
        if (!privileged)
            return new(mode, false, hasPassingDevice, false, NotPrivileged);
        if (hasPassingDevice)
            return new(mode, true, true, false, PassingDevice);
        if (exemptUntil is not null)
            return new(mode, true, false, true, BreakGlassExempt, exemptUntil);
        return new(mode, true, false, false, enabledDevices == 0 ? NoEnrolledDevice : NoPassingFreshDevice);
    }
}

/// <summary>Device posture gate used by console access (and sign-in). Implemented in the API layer.</summary>
public interface IOperatorDevicePostureGate
{
    /// <summary>Whether a privileged user may receive console groups; logs the decision in Warn mode.</summary>
    Task<OperatorDevicePostureDecision> EvaluateConsoleAccessAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>
/// The signed report format (version 1). See docs/security/device-posture-report-format.md.
/// Algorithm: ECDSA P-256 with SHA-256 over the UTF-8 bytes of <see cref="Canonical"/>.
/// </summary>
public static class OperatorDevicePostureReportFormat
{
    public const string Version = "hishope-device-posture-v1";
    public const string SignatureHeader = "X-Device-Signature";
    public const string TimestampFormat = "yyyy-MM-ddTHH:mm:ssZ";
    public const string PatchDateFormat = "yyyy-MM-dd";
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    // \z, not $: "$" would also match before a trailing newline, which could shift canonical lines.
    private static readonly Regex NoncePattern = new(@"^[A-Za-z0-9_-]{16,128}\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex OsVersionPattern = new(@"^[A-Za-z0-9 ._+()/-]{1,64}\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Lines joined with a single LF, no trailing newline.</summary>
    public static string Canonical(
        Guid deviceId, string timestamp, string nonce, string osVersion, string lastPatchDate,
        bool diskEncryption, bool screenLock, bool firewall) =>
        string.Join('\n',
            Version,
            deviceId.ToString("D"),
            timestamp,
            nonce,
            osVersion,
            lastPatchDate,
            Bool(diskEncryption),
            Bool(screenLock),
            Bool(firewall));

    public static bool IsValidNonce(string? nonce) => nonce is not null && NoncePattern.IsMatch(nonce);

    public static bool IsValidOsVersion(string? osVersion) => osVersion is not null && OsVersionPattern.IsMatch(osVersion);

    public static bool TryParseTimestamp(string? value, out DateTime utc) =>
        DateTime.TryParseExact(value, TimestampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);

    public static bool TryParsePatchDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, PatchDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>
    /// Accepts a PEM "PUBLIC KEY" block or base64 DER SubjectPublicKeyInfo of an ECDSA P-256 key and
    /// returns the normalized base64 DER and its fingerprint.
    /// </summary>
    public static bool TryNormalizePublicKey(string? input, out string spkiBase64, out string fingerprint)
    {
        spkiBase64 = string.Empty;
        fingerprint = string.Empty;
        if (string.IsNullOrWhiteSpace(input) || input.Length > 4096)
            return false;
        try
        {
            using var key = ECDsa.Create();
            var text = input.Trim();
            if (text.StartsWith("-----BEGIN", StringComparison.Ordinal))
                key.ImportFromPem(text);
            else
                key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(text), out _);
            var parameters = key.ExportParameters(includePrivateParameters: false);
            if (!IsP256(parameters.Curve))
                return false;
            var der = key.ExportSubjectPublicKeyInfo();
            spkiBase64 = Convert.ToBase64String(der);
            fingerprint = Fingerprint(der);
            return true;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    public static string Fingerprint(byte[] spkiDer) =>
        "SHA256:" + Convert.ToBase64String(SHA256.HashData(spkiDer)).TrimEnd('=');

    /// <summary>
    /// Verifies a base64url (or base64) signature: 64-byte IEEE P1363 r||s, or a DER sequence.
    /// Any malformed input is a failed verification, never an exception.
    /// </summary>
    public static bool Verify(string spkiBase64, string canonical, string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature) || signature.Length > 256)
            return false;
        try
        {
            var signatureBytes = DecodeBase64Url(signature.Trim());
            if (signatureBytes is null)
                return false;
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(spkiBase64), out _);
            if (!IsP256(key.ExportParameters(false).Curve))
                return false;
            var data = Encoding.UTF8.GetBytes(canonical);
            var format = signatureBytes.Length == 64
                ? DSASignatureFormat.IeeeP1363FixedFieldConcatenation
                : DSASignatureFormat.Rfc3279DerSequence;
            return key.VerifyData(data, signatureBytes, HashAlgorithmName.SHA256, format);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    public static byte[]? DecodeBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        switch (normalized.Length % 4)
        {
            case 2: normalized += "=="; break;
            case 3: normalized += "="; break;
            case 1: return null;
        }
        try
        {
            return Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool IsP256(ECCurve curve) =>
        curve.IsNamed && (curve.Oid.Value == "1.2.840.10045.3.1.7" ||
                          string.Equals(curve.Oid.FriendlyName, "nistP256", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(curve.Oid.FriendlyName, "ECDSA_P256", StringComparison.OrdinalIgnoreCase));

    private static string Bool(bool value) => value ? "true" : "false";
}
