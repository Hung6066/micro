using System.Net;

namespace His.Hope.IdentityService.Application.KnownDevices;

/// <summary>
/// What a location lookup may use. The Cloudflare headers are only filled in when the
/// request reached the service through a configured trusted proxy
/// (ForwardedHeaders:KnownNetworks/KnownProxies); otherwise a client could send them itself.
/// </summary>
public sealed record ApproximateLocationLookup(
    IPAddress? ClientAddress,
    bool ViaTrustedProxy,
    string? Country,
    string? Region,
    string? City);

/// <summary>
/// Approximate sign-in location for the known-device list and new sign-in notifications.
/// The default implementation reads Cloudflare's visitor-location headers; a GeoIP database
/// can be added behind the same interface.
/// </summary>
public interface IApproximateLocationResolver
{
    /// <returns>"City, Region, CC" or a shorter form, or null when unknown.</returns>
    string? Resolve(ApproximateLocationLookup lookup);
}

public sealed class CloudflareApproximateLocationResolver : IApproximateLocationResolver
{
    private const int MaxLength = 120;

    public string? Resolve(ApproximateLocationLookup lookup)
    {
        if (!lookup.ViaTrustedProxy)
            return null;

        var country = Clean(lookup.Country, 2)?.ToUpperInvariant();
        // XX: unknown country, T1: Tor exit node.
        if (country is "XX" or "T1")
            country = null;
        var parts = new[] { Clean(lookup.City, 60), Clean(lookup.Region, 60), country }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (parts.Length == 0)
            return null;
        var location = string.Join(", ", parts);
        return location.Length > MaxLength ? location[..MaxLength] : location;
    }

    private static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var cleaned = new string(value.Trim().Where(character => !char.IsControl(character) && character is not '<' and not '>').ToArray());
        if (cleaned.Length == 0)
            return null;
        return cleaned.Length > maxLength ? cleaned[..maxLength] : cleaned;
    }
}
