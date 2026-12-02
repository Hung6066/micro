using System.Security.Claims;
using His.Hope.SharedKernel.Protocol;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.OpenIddict;
using His.Hope.IdentityService.Domain.Entities;
using Microsoft.AspNetCore.Identity;

namespace His.Hope.IdentityService.Api.Services;

internal static class HumanSessionAuthClaims
{
    public static async Task<(IReadOnlyList<string> Permissions, Claim[] AdditionalClaims)> ResolveAsync(
        IApplicationDbContext db,
        IIdentityService identityService,
        User user,
        CancellationToken cancellationToken = default)
    {
        var permissions = await identityService.GetEffectivePermissionsAsync(user.Id, cancellationToken);
        // Same grant order as the token endpoint, so tenant_id does not depend on claim read order.
        var tenantMemberships = (await TenantMembershipOrdering.LoadAsync(db, user.Id, cancellationToken)).ToArray();

        var additionalClaims = new List<Claim>();
        foreach (var membership in tenantMemberships)
            additionalClaims.Add(new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.TenantMembership, membership));

        if (tenantMemberships.Length > 0)
        {
            additionalClaims.Add(new Claim(HisHopeProtocolConstants.Claims.TenantId, tenantMemberships[0]));
            if (tenantMemberships.Length > 1)
                additionalClaims.Add(new Claim("tenant_memberships", string.Join(",", tenantMemberships)));
        }

        return (permissions, additionalClaims.ToArray());
    }
}
