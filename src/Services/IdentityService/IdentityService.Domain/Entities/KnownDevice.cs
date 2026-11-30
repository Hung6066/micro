namespace His.Hope.IdentityService.Domain.Entities;

/// <summary>
/// A browser or app a user has signed in from. The browser holds a random token in a
/// long-lived HttpOnly cookie; only its SHA-256 hash is stored here. A device is familiar
/// when its row is trusted (<see cref="TrustedAt"/> set, after a sign-in that completed MFA
/// or a number-match approval) and not revoked. The full client IP is never stored.
/// </summary>
public class KnownDevice
{
    public const int NameMaxLength = 80;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }

    /// <summary>Lowercase hex SHA-256 of the device cookie token.</summary>
    public string DeviceTokenHash { get; set; } = string.Empty;

    /// <summary>Name shown to the user; editable, defaults to e.g. "Chrome trên Windows".</summary>
    public string Name { get; set; } = string.Empty;

    public string Browser { get; set; } = string.Empty;
    public string Os { get; set; } = string.Empty;

    /// <summary>desktop, mobile, tablet or unknown.</summary>
    public string DeviceType { get; set; } = string.Empty;

    public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

    /// <summary>IPv4 /24 or IPv6 /48 network of the last sign-in, never the full address.</summary>
    public string? LastIpMasked { get; set; }

    /// <summary>Approximate location of the last sign-in (city, region, country), when known.</summary>
    public string? LastLocation { get; set; }

    /// <summary>Null while the device has been seen but not trusted.</summary>
    public DateTime? TrustedAt { get; set; }

    /// <summary>Set when the user forgot the device or reported it with "Không phải tôi".</summary>
    public DateTime? RevokedAt { get; set; }

    /// <summary>
    /// Last remote sign-out of this device. Refresh tokens and authorization codes issued to a
    /// sign-in at or before this time are refused at the token endpoint.
    /// </summary>
    public DateTime? SignedOutAt { get; set; }

    public bool IsTrusted => TrustedAt is not null && RevokedAt is null;
}
