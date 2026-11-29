namespace His.Hope.IdentityService.Domain.Entities;

/// <summary>
/// Zero Trust 3.6: a super admin signs off the access review minutes of one quarter. The
/// row keeps the SHA-256 digest of the canonical minutes the signer saw, so a later change
/// to the inventory or the decisions is visible as a digest mismatch.
/// </summary>
public class AccessReviewSignOff
{
    public Guid Id { get; set; }

    /// <summary>"yyyy-Qn", for example "2026-Q4".</summary>
    public string Quarter { get; set; } = string.Empty;

    public Guid SignedBy { get; set; }
    public string SignedByEmail { get; set; } = string.Empty;
    public DateTime SignedAt { get; set; }

    /// <summary>Lower-case hex SHA-256 of the canonical minutes JSON.</summary>
    public string Digest { get; set; } = string.Empty;
}
