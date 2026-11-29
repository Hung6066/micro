namespace His.Hope.IdentityService.Domain.Entities;

/// <summary>
/// Zero Trust 2.3: a workstation an operator uses for privileged work. The device holds an
/// ECDSA P-256 key pair; the public key is enrolled here and every posture report the
/// device agent sends is signed with the private key. The latest report and its evaluation
/// are kept on the row, the history in <see cref="OperatorDevicePostureReport"/>.
/// </summary>
public class OperatorDevice
{
    public const string PlatformWindows = "windows";
    public const string PlatformMacos = "macos";
    public const string PlatformLinux = "linux";

    public static readonly IReadOnlyList<string> Platforms = [PlatformWindows, PlatformMacos, PlatformLinux];

    public Guid Id { get; set; }
    public Guid OwnerUserId { get; set; }

    /// <summary>Short name chosen by the owner, unique per owner.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>windows, macos or linux.</summary>
    public string Platform { get; set; } = string.Empty;

    /// <summary>Base64 DER SubjectPublicKeyInfo of the ECDSA P-256 key.</summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>"SHA256:" + unpadded base64 of SHA-256 over the DER SubjectPublicKeyInfo.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    public DateTime EnrolledAt { get; set; }
    public Guid EnrolledBy { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime? DisabledAt { get; set; }
    public Guid? DisabledBy { get; set; }

    /// <summary>Server time the latest accepted report arrived.</summary>
    public DateTime? LastReportAt { get; set; }

    /// <summary>Device time the latest accepted report was signed.</summary>
    public DateTime? LastReportTimestamp { get; set; }

    public string? OsVersion { get; set; }
    public DateOnly? LastPatchDate { get; set; }
    public bool? DiskEncryption { get; set; }
    public bool? ScreenLock { get; set; }
    public bool? Firewall { get; set; }

    /// <summary>pass, warn or fail for the latest report; null until the first report.</summary>
    public string? PostureStatus { get; set; }

    /// <summary>JSON array of machine-readable reasons for <see cref="PostureStatus"/>.</summary>
    public string? PostureReasons { get; set; }
}
