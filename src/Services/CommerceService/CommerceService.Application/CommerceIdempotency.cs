using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace His.Hope.CommerceService.Application;

/// <summary>
/// Turns a client's <c>Idempotency-Key</c> into a stable resource id, so a retried or
/// double-submitted create resolves to the resource the first call made instead of a new one.
/// The id is scoped by operation, tenant and user: the same key from another buyer or tenant
/// yields a different id.
/// </summary>
public static partial class CommerceIdempotency
{
    public const string HeaderName = "Idempotency-Key";

    [GeneratedRegex("^[A-Za-z0-9._:-]{8,128}$")]
    private static partial Regex KeyPattern();

    /// <summary>True for a missing key (the call is not idempotent) or a well-formed one.</summary>
    public static bool TryNormalizeKey(string? raw, out string? key)
    {
        key = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        return key is null || KeyPattern().IsMatch(key);
    }

    public static Guid DeriveId(string operation, string tenantKey, string userId, string key)
    {
        var material = $"commerce:{operation}:{tenantKey.Trim().ToLowerInvariant()}:{userId.Trim()}:{key}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        var bytes = hash.AsSpan(0, 16).ToArray();
        // RFC 9562 version 8 (custom) and the RFC variant bits.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
