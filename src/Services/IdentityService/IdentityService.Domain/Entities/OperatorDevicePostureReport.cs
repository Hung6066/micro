namespace His.Hope.IdentityService.Domain.Entities;

/// <summary>
/// One accepted (signature, time window and nonce verified) posture report of an
/// <see cref="OperatorDevice"/>. Bounded per device; the oldest rows are pruned.
/// </summary>
public class OperatorDevicePostureReport
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime ReportTimestamp { get; set; }
    public string OsVersion { get; set; } = string.Empty;
    public DateOnly LastPatchDate { get; set; }
    public bool DiskEncryption { get; set; }
    public bool ScreenLock { get; set; }
    public bool Firewall { get; set; }

    /// <summary>pass, warn or fail.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>JSON array of machine-readable reasons.</summary>
    public string Reasons { get; set; } = "[]";
}
