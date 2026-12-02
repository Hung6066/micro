using System.Security.Cryptography;
using FluentAssertions;
using His.Hope.IdentityService.Domain.Entities;

namespace His.Hope.IdentityService.Domain.Tests;

/// <summary>Keyed (HMAC-SHA256) audit chain next to legacy SHA-256 rows, with key rotation.</summary>
public class AuditLogIntegrityHmacTests
{
    private static readonly byte[] KeyV1 = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] KeyV2 = RandomNumberGenerator.GetBytes(48);

    private static byte[]? Resolve(string keyId) => keyId switch
    {
        "audit-v1" => KeyV1,
        "audit-v2" => KeyV2,
        _ => null
    };

    [Fact]
    public void Mixed_chain_of_legacy_and_rotated_hmac_rows_verifies()
    {
        var chain = BuildChain(null, null, "audit-v1", "audit-v1", "audit-v2");

        AuditLogIntegrity.VerifyChainDetailed(chain, Resolve, rejectSchemeDowngrade: true).IsValid.Should().BeTrue();
        chain[2].IntegrityHash.Should().HaveLength(64).And.NotBe(AuditLogIntegrity.ComputeHash(chain[2], chain[1].IntegrityHash));
    }

    [Fact]
    public void Legacy_overload_still_verifies_a_legacy_chain_and_rejects_keyed_rows()
    {
        var legacy = BuildChain(null, null);
        AuditLogIntegrity.VerifyChain(legacy).Should().BeTrue();

        var mixed = BuildChain(null, "audit-v1");
        AuditLogIntegrity.VerifyChainDetailed(mixed).FailureReason.Should().Be("unknown-integrity-key");
    }

    [Fact]
    public void Edited_hmac_row_is_detected()
    {
        var chain = BuildChain(null, "audit-v1", "audit-v1");
        chain[1].ResourceId = "edited";

        var result = AuditLogIntegrity.VerifyChainDetailed(chain, Resolve);

        result.IsValid.Should().BeFalse();
        result.FailureReason.Should().Be("hash-mismatch");
        result.InvalidIndex.Should().Be(1);
    }

    [Fact]
    public void Recomputed_hash_without_the_key_is_detected()
    {
        var chain = BuildChain(null, "audit-v1");
        chain[1].ResourceId = "edited";
        // An attacker with database access but without the key cannot produce the MAC.
        chain[1].IntegrityHash = AuditLogIntegrity.ComputeHmac(chain[1], chain[0].IntegrityHash, "audit-v1", RandomNumberGenerator.GetBytes(32));

        AuditLogIntegrity.VerifyChainDetailed(chain, Resolve).FailureReason.Should().Be("hash-mismatch");
    }

    [Fact]
    public void Relabelling_a_row_to_another_key_is_detected()
    {
        var chain = BuildChain(null, "audit-v1");
        chain[1].IntegrityKeyId = "audit-v2";

        AuditLogIntegrity.VerifyChainDetailed(chain, Resolve).FailureReason.Should().Be("hash-mismatch");
    }

    [Fact]
    public void Row_signed_with_a_retired_key_that_is_no_longer_configured_fails_as_unknown_key()
    {
        var chain = BuildChain("audit-v1", "audit-v2");

        var result = AuditLogIntegrity.VerifyChainDetailed(chain, keyId => keyId == "audit-v2" ? KeyV2 : null);

        result.FailureReason.Should().Be("unknown-integrity-key");
        result.InvalidIndex.Should().Be(0);
    }

    [Fact]
    public void Downgrading_the_newest_row_to_a_legacy_link_is_detected_while_hmac_is_on()
    {
        var chain = BuildChain(null, "audit-v1", "audit-v1");
        var head = chain[2];
        head.ResourceId = "edited";
        head.IntegrityKeyId = null;
        head.IntegrityHash = AuditLogIntegrity.ComputeHash(head, head.PreviousIntegrityHash);

        AuditLogIntegrity.VerifyChainDetailed(chain, Resolve, rejectSchemeDowngrade: true)
            .FailureReason.Should().Be("integrity-scheme-downgrade");
        // Not enforced once the mode is back to Sha256 (a deliberate roll-back is not an alarm).
        AuditLogIntegrity.VerifyChainDetailed(chain, Resolve).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Short_keys_are_rejected()
    {
        var entry = new AuditLog { UserId = "u", Action = "READ", ResourceType = "T", IntegritySequence = 1 };

        var act = () => AuditLogIntegrity.ComputeHmac(entry, null, "audit-v1", new byte[16]);

        act.Should().Throw<ArgumentException>();
    }

    private static List<AuditLog> BuildChain(params string?[] keyIds)
    {
        var chain = new List<AuditLog>();
        string? previous = null;
        var timestamp = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc);
        for (var index = 0; index < keyIds.Length; index++)
        {
            var entry = new AuditLog
            {
                UserId = $"user-{index}",
                Action = "READ",
                ResourceType = "Patient",
                ResourceId = $"patient-{index}",
                Timestamp = timestamp.AddSeconds(index),
                IntegritySequence = index + 1,
                PreviousIntegrityHash = previous,
                IntegrityKeyId = keyIds[index]
            };
            entry.IntegrityHash = keyIds[index] is { } keyId
                ? AuditLogIntegrity.ComputeHmac(entry, previous, keyId, Resolve(keyId)!)
                : AuditLogIntegrity.ComputeHash(entry, previous);
            previous = entry.IntegrityHash;
            chain.Add(entry);
        }
        return chain;
    }
}
