namespace His.Hope.IdentityService.Domain.Entities;

/// <summary>
/// Maker-checker request for time-bound (JIT) role access. Approval adds only the
/// requested roles the subject does not already hold and records them in
/// <see cref="GrantedRoleIdsJson"/>; the access ends at <see cref="AccessExpiresAt"/>
/// (or earlier on revocation), when exactly those roles are removed again.
/// </summary>
public sealed class AccessRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubjectUserId { get; set; }
    public string RequestedBy { get; set; } = string.Empty;
    public string RoleIdsJson { get; set; } = "[]";
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
    public string? ApprovedBy { get; set; }
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
    /// <summary>Pending deadline: the request can only be approved before this time.</summary>
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddHours(24);

    /// <summary>How long the access lasts once approved (the create contract's ExpiryHours, 1 to 72).</summary>
    public int AccessDurationHours { get; set; } = 24;

    /// <summary>
    /// Role ids this approval actually added (requested roles the subject did not already hold).
    /// Null on requests approved before time-bound access existed (legacy, never auto-revoked).
    /// </summary>
    public string? GrantedRoleIdsJson { get; set; }

    /// <summary>End of the access window (approval time plus <see cref="AccessDurationHours"/>). Null for legacy approvals.</summary>
    public DateTime? AccessExpiresAt { get; set; }

    /// <summary>When the granted roles were removed (expiry sweep or early revocation).</summary>
    public DateTime? AccessRevokedAt { get; set; }
}
