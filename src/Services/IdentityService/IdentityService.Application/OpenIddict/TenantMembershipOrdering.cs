using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.SharedKernel.Protocol;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Application.OpenIddict;

/// <summary>
/// A user's <c>tenant_membership</c> values in a stable order: the order the memberships were
/// granted (ascending claim id). The first one is the default <c>tenant_id</c> (ADR 019 section 8).
/// </summary>
/// <remarks>
/// <c>UserManager.GetClaimsAsync</c> has no ORDER BY, so the "first claim" used before was only
/// usually the first granted one and could change after VACUUM, updates or a restore. Grant order
/// keeps what users get today, deterministically. An explicit per-user primary tenant can later
/// take precedence over it.
/// </remarks>
public static class TenantMembershipOrdering
{
    /// <summary>Memberships of a user, oldest grant first, blanks dropped, case-insensitive duplicates removed.</summary>
    public static async Task<List<string>> LoadAsync(IApplicationDbContext db, Guid userId, CancellationToken cancellationToken = default)
    {
        var values = await db.UserClaims
            .AsNoTracking()
            .Where(claim => claim.UserId == userId && claim.ClaimType == HisHopeProtocolConstants.Claims.TenantMembership)
            .OrderBy(claim => claim.Id)
            .Select(claim => claim.ClaimValue)
            .ToListAsync(cancellationToken);
        return Normalize(values);
    }

    /// <summary>Keeps the given (grant) order; drops blanks and later case-insensitive duplicates.</summary>
    public static List<string> Normalize(IEnumerable<string?> membershipsInGrantOrder) =>
        membershipsInGrantOrder
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
