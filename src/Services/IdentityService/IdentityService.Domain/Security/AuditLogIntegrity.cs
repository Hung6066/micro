using System.Security.Cryptography;
using System.Text;

namespace His.Hope.IdentityService.Domain.Entities;

public sealed record AuditLogIntegrityVerificationResult(
    bool IsValid,
    int EntriesChecked,
    int? InvalidIndex = null,
    string? FailureReason = null,
    long? ExpectedSequence = null,
    long? ActualSequence = null);

/// <summary>
/// Computes and verifies the tamper-evident link for append-only audit entries.
/// The canonical form is deliberately length-prefixed so optional values cannot
/// create ambiguous concatenations.
/// </summary>
public static class AuditLogIntegrity
{
    /// <summary>Scheme tag bound into keyed hashes so a keyed and an unkeyed digest never collide.</summary>
    public const string HmacScheme = "hmac-sha256";

    /// <summary>Maximum length of <see cref="AuditLog.IntegrityKeyId"/> (column width).</summary>
    public const int MaxKeyIdLength = 64;

    /// <summary>
    /// Legacy (v1) link: SHA-256 over the canonical form. Used for every row whose
    /// <see cref="AuditLog.IntegrityKeyId"/> is null.
    /// </summary>
    public static string ComputeHash(AuditLog entry, string? previousIntegrityHash)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(entry, previousIntegrityHash)))).ToLowerInvariant();
    }

    /// <summary>
    /// Keyed (v2) link: HMAC-SHA256 with the key named by <paramref name="keyId"/>. The key id
    /// and scheme are part of the MAC input, so a row cannot be re-labelled to another key or
    /// downgraded to the unkeyed scheme without the key. Same 64-character hex shape as v1.
    /// </summary>
    public static string ComputeHmac(AuditLog entry, string? previousIntegrityHash, string keyId, ReadOnlySpan<byte> key)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        if (key.Length < 32)
            throw new ArgumentException("Audit integrity HMAC keys must be at least 32 bytes.", nameof(key));

        var canonical = string.Join('|',
            Canonical(entry, previousIntegrityHash),
            Field(HmacScheme),
            Field(keyId));
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    /// <summary>
    /// The hash <paramref name="entry"/> must carry: v1 when it has no key id, otherwise the
    /// HMAC with the key <paramref name="resolveKey"/> returns for that id. Null when the row
    /// names a key that is not available (reported as <c>unknown-integrity-key</c>).
    /// </summary>
    public static string? ComputeExpectedHash(
        AuditLog entry,
        string? previousIntegrityHash,
        Func<string, byte[]?>? resolveKey)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IntegrityKeyId is null)
            return ComputeHash(entry, previousIntegrityHash);

        var key = resolveKey?.Invoke(entry.IntegrityKeyId);
        return key is null ? null : ComputeHmac(entry, previousIntegrityHash, entry.IntegrityKeyId, key);
    }

    private static string Canonical(AuditLog entry, string? previousIntegrityHash) =>
        string.Join('|',
            Field(entry.Id.ToString("D")),
            Field(entry.UserId),
            Field(entry.UserName),
            Field(entry.Action),
            Field(entry.ResourceType),
            Field(entry.ResourceId),
            Field(entry.Details),
            Field(entry.IpAddress),
            Field(entry.UserAgent),
            Field(entry.CorrelationId),
            Field(entry.Outcome),
            Field(entry.BeforeJson),
            Field(entry.AfterJson),
            Field(entry.Source),
            Field(NormalizeTimestamp(entry.Timestamp).ToString("O")),
            Field(entry.IntegritySequence?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Field(previousIntegrityHash));

    public static bool VerifyChain(IReadOnlyList<AuditLog> entries)
        => VerifyChainDetailed(entries).IsValid;

    public static bool VerifyChain(IReadOnlyList<AuditLog> entries, Func<string, byte[]?>? resolveKey)
        => VerifyChainDetailed(entries, resolveKey).IsValid;

    /// <summary>
    /// True when a legacy (unkeyed) row follows a keyed one. Without the key an attacker can
    /// rewrite the newest rows as legacy links, so while HMAC mode is on this is a failure
    /// (<c>integrity-scheme-downgrade</c>). It is not enforced while the mode is Sha256, so
    /// switching the mode back does not raise false alarms.
    /// </summary>
    public static bool IsSchemeDowngrade(bool keyedRowSeen, AuditLog entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return keyedRowSeen && entry.IntegrityKeyId is null;
    }

    public static AuditLogIntegrityVerificationResult VerifyChainDetailed(
        IReadOnlyList<AuditLog> entries)
        => VerifyChainDetailed(entries, resolveKey: null);

    /// <summary>
    /// Verifies a chain that may mix v1 (unkeyed) and v2 (HMAC) rows and several HMAC key ids.
    /// </summary>
    public static AuditLogIntegrityVerificationResult VerifyChainDetailed(
        IReadOnlyList<AuditLog> entries,
        Func<string, byte[]?>? resolveKey,
        bool rejectSchemeDowngrade = false)
    {
        ArgumentNullException.ThrowIfNull(entries);

        string? previous = null;
        long? previousSequence = null;
        var keyedRowSeen = false;
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (rejectSchemeDowngrade && IsSchemeDowngrade(keyedRowSeen, entry))
                return Invalid(entries, index, "integrity-scheme-downgrade", null, entry.IntegritySequence);
            keyedRowSeen |= entry.IntegrityKeyId is not null;
            if (entry.IntegritySequence is null)
                return Invalid(entries, index, "missing-sequence", previousSequence, null);

            if (previousSequence is not null && entry.IntegritySequence <= previousSequence)
                return Invalid(entries, index, "non-increasing-sequence", previousSequence + 1, entry.IntegritySequence);

            if (!string.Equals(entry.PreviousIntegrityHash, previous, StringComparison.Ordinal))
                return Invalid(entries, index, "previous-hash-mismatch", null, entry.IntegritySequence);

            if (string.IsNullOrWhiteSpace(entry.IntegrityHash))
                return Invalid(entries, index, "missing-hash", null, entry.IntegritySequence);

            var expectedHash = ComputeExpectedHash(entry, previous, resolveKey);
            if (expectedHash is null)
                return Invalid(entries, index, "unknown-integrity-key", null, entry.IntegritySequence);
            if (!CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(entry.IntegrityHash),
                    Encoding.ASCII.GetBytes(expectedHash)))
                return Invalid(entries, index, "hash-mismatch", null, entry.IntegritySequence);

            previous = entry.IntegrityHash;
            previousSequence = entry.IntegritySequence;
        }

        return new AuditLogIntegrityVerificationResult(true, entries.Count);
    }

    private static AuditLogIntegrityVerificationResult Invalid(
        IReadOnlyList<AuditLog> entries,
        int index,
        string reason,
        long? expectedSequence,
        long? actualSequence)
        => new(false, index, index, reason, expectedSequence, actualSequence);

    private static string Field(string? value) => value is null
        ? "-1:"
        : $"{value.Length}:{value}";

    // PostgreSQL timestamp/timestamptz stores microsecond precision. Hash the
    // persisted representation so verification survives provider round-trip.
    private static DateTime NormalizeTimestamp(DateTime value)
    {
        var utc = value.ToUniversalTime();
        return new DateTime(
            utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond,
            DateTimeKind.Utc);
    }
}
