namespace His.Hope.IdentityService.Application.KnownDevices;

public sealed record UserAgentInfo(string Browser, string Os, string DeviceType);

/// <summary>
/// Small user-agent classifier for the known-device list: browser family, operating system
/// and device type only. Versions are dropped on purpose; they change on every update and
/// would make one browser look like many devices.
/// </summary>
public static class UserAgentParser
{
    public const string Unknown = "Unknown";
    public const string Desktop = "desktop";
    public const string Mobile = "mobile";
    public const string Tablet = "tablet";
    public const string UnknownType = "unknown";

    public static UserAgentInfo Parse(string? userAgent)
    {
        var ua = userAgent ?? string.Empty;
        return new(ParseBrowser(ua), ParseOs(ua), ParseDeviceType(ua));
    }

    /// <summary>"Chrome trên Windows" (vi) or "Chrome on Windows" (en).</summary>
    public static string DefaultName(UserAgentInfo info, string? language = null)
    {
        var english = language?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true;
        var browserKnown = info.Browser != Unknown;
        var osKnown = info.Os != Unknown;
        if (browserKnown && osKnown)
            return english ? $"{info.Browser} on {info.Os}" : $"{info.Browser} trên {info.Os}";
        if (browserKnown)
            return info.Browser;
        if (osKnown)
            return english ? $"Device on {info.Os}" : $"Thiết bị {info.Os}";
        return english ? "Unknown device" : "Thiết bị không xác định";
    }

    private static string ParseBrowser(string ua)
    {
        if (Has(ua, "HisHope")) return "His.Hope";
        if (Has(ua, "Edg/") || Has(ua, "EdgA/") || Has(ua, "EdgiOS/")) return "Edge";
        if (Has(ua, "OPR/") || Has(ua, "Opera")) return "Opera";
        if (Has(ua, "SamsungBrowser/")) return "Samsung Internet";
        if (Has(ua, "Firefox/") || Has(ua, "FxiOS/")) return "Firefox";
        if (Has(ua, "Chrome/") || Has(ua, "CriOS/") || Has(ua, "Chromium/")) return "Chrome";
        if (Has(ua, "Safari/") && Has(ua, "Version/")) return "Safari";
        return Unknown;
    }

    private static string ParseOs(string ua)
    {
        if (Has(ua, "Windows")) return "Windows";
        if (Has(ua, "iPhone") || Has(ua, "iPad") || Has(ua, "iPod")) return "iOS";
        if (Has(ua, "Android")) return "Android";
        if (Has(ua, "CrOS")) return "ChromeOS";
        if (Has(ua, "Mac OS X") || Has(ua, "Macintosh")) return "macOS";
        if (Has(ua, "Linux")) return "Linux";
        return Unknown;
    }

    private static string ParseDeviceType(string ua)
    {
        if (Has(ua, "iPad") || Has(ua, "Tablet") || (Has(ua, "Android") && !Has(ua, "Mobile")))
            return Tablet;
        if (Has(ua, "Mobi") || Has(ua, "iPhone") || Has(ua, "iPod"))
            return Mobile;
        if (Has(ua, "Windows") || Has(ua, "Macintosh") || Has(ua, "CrOS") || Has(ua, "X11") || Has(ua, "Linux"))
            return Desktop;
        return UnknownType;
    }

    private static bool Has(string ua, string token) => ua.Contains(token, StringComparison.OrdinalIgnoreCase);
}
