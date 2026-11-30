using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace His.Hope.IdentityService.Application.KnownDevices;

public enum UnfamiliarDeviceMode
{
    /// <summary>No registry, notifications or device approval; legacy familiarity check only.</summary>
    Off,
    /// <summary>Registry, new sign-in notifications and device approval; nothing is blocked.</summary>
    Warn,
    /// <summary>As Warn, and only a trusted registry device counts as familiar.</summary>
    Enforce
}

public static class UnfamiliarDevicePolicy
{
    public const string ModeKey = "Security:UnfamiliarDevice:Mode";
    public const string NotificationEnabledKey = "Security:NewDeviceNotification:Enabled";

    /// <summary>Claim on the sign-in cookie and the session token: the known device id.</summary>
    public const string DeviceClaim = "known_device_id";

    /// <summary>The MFA method name of "Có phải bạn không?" number matching.</summary>
    public const string DeviceApprovalMethod = "deviceApproval";

    /// <summary>amr value of a sign-in finished by device approval.</summary>
    public const string DeviceApprovalAmr = "device_approval";

    public static UnfamiliarDeviceMode ResolveMode(IConfiguration? configuration) =>
        Enum.TryParse<UnfamiliarDeviceMode>(configuration?[ModeKey], ignoreCase: true, out var mode)
            ? mode
            : UnfamiliarDeviceMode.Warn;

    public static bool NotificationsEnabled(IConfiguration? configuration) =>
        ResolveMode(configuration) != UnfamiliarDeviceMode.Off &&
        !string.Equals(configuration?[NotificationEnabledKey], "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>Lowercase hex SHA-256 of a device cookie token.</summary>
    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}
