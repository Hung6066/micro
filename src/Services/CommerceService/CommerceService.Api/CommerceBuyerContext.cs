using His.Hope.CommerceService.Application.Organizations;
using Microsoft.Extensions.Caching.Memory;

namespace His.Hope.CommerceService.Api;

/// <summary>
/// Who a buyer request acts for: a buyer company (the person's role in it decides what they may do) or the
/// person themself (retail). Design: docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md, sections 2 (D3, D4) and 14.
/// </summary>
public sealed record CommerceBuyerContext(
    string UserId,
    BuyerOrganizationSnapshot? Organization,
    string? Role,
    decimal? SpendingLimit,
    string? Error)
{
    public bool IsOrganization => Organization is not null;

    /// <summary>Cart storage key: a person has one personal cart and one cart per company.</summary>
    public string CartOwnerKey => Organization is null ? UserId : $"{UserId}#org:{Organization.Id:D}";

    public bool OrganizationActive => Organization?.Status == BuyerOrganizationStatuses.Active;

    /// <summary>Admins, approvers and purchasers buy; viewers only look.</summary>
    public bool CanBuy => Organization is null ||
                          (OrganizationActive && Role is BuyerMemberRoles.Admin or BuyerMemberRoles.Approver or BuyerMemberRoles.Purchaser);

    /// <summary>Admins and approvers may answer any quote of the company; purchasers only their own.</summary>
    public bool CanDecideAnyQuote => Role is BuyerMemberRoles.Admin or BuyerMemberRoles.Approver;
}

public sealed class CommerceOrganizationsOptions
{
    public const string SectionName = "Commerce:Organizations";

    /// <summary>Off: every buyer request is personal, exactly as before buyer companies existed.</summary>
    public bool Enabled { get; set; }

    /// <summary>How long a person's memberships are cached per pod (removal takes effect within this time).</summary>
    public int MembershipCacheSeconds { get; set; } = 30;

    /// <summary>
    /// Company admins must have signed in with a second factor (amr contains mfa/otp/passkey/...) before they
    /// manage members or invite people. Decided by the product owner on 2026-12-04: admins only.
    /// </summary>
    public bool RequireMfaForCompanyAdmins { get; set; } = true;
}

/// <summary>Whether the signed-in session used a second factor (same factors IdentityService's step-up accepts).</summary>
public static class CommerceAuthenticationStrength
{
    private static readonly HashSet<string> SecondFactors = new(StringComparer.OrdinalIgnoreCase)
    {
        "mfa", "otp", "totp", "hwk", "passkey", "webauthn", "device_approval",
    };

    public static bool HasMfa(System.Security.Claims.ClaimsPrincipal user) =>
        user.FindAll(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod)
            .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(SecondFactors.Contains);
}

public sealed class CommerceBuyerContextResolver(
    ICommerceOrganizationPersistence organizations,
    IMemoryCache cache,
    Microsoft.Extensions.Options.IOptions<CommerceOrganizationsOptions> options)
{
    public const string HeaderName = "X-Buyer-Organization";
    public const string PersonalValue = "personal";

    public bool Enabled => options.Value.Enabled;

    /// <summary>True when this company admin still has to sign in with a second factor.</summary>
    public bool AdminNeedsMfa(HttpContext context, CommerceBuyerContext buyer) =>
        options.Value.RequireMfaForCompanyAdmins && buyer.Role == BuyerMemberRoles.Admin &&
        !CommerceAuthenticationStrength.HasMfa(context.User);

    public async Task<CommerceBuyerContext> ResolveAsync(HttpContext context, string tenantKey, string userId, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
            return new CommerceBuyerContext(userId, null, null, null, null);

        var requested = context.Request.Headers[HeaderName].FirstOrDefault()?.Trim();
        if (string.Equals(requested, PersonalValue, StringComparison.OrdinalIgnoreCase))
            return new CommerceBuyerContext(userId, null, null, null, null);

        var memberships = await MembershipsAsync(tenantKey, userId, cancellationToken);
        BuyerMemberSnapshot? membership;
        if (!string.IsNullOrEmpty(requested))
        {
            // A company the person is not in answers like one that does not exist.
            membership = Guid.TryParse(requested, out var organizationId)
                ? memberships.FirstOrDefault(m => m.OrganizationId == organizationId)
                : null;
            if (membership is null)
                return new CommerceBuyerContext(userId, null, null, null, "organization_not_found");
        }
        else if (memberships.Count == 0)
        {
            return new CommerceBuyerContext(userId, null, null, null, null);
        }
        else if (memberships.Count > 1)
        {
            return new CommerceBuyerContext(userId, null, null, null, "organization_required");
        }
        else
        {
            membership = memberships[0];
        }

        var organization = await organizations.GetAsync(membership.OrganizationId, tenantKey, cancellationToken);
        return organization is null
            ? new CommerceBuyerContext(userId, null, null, null, "organization_not_found")
            : new CommerceBuyerContext(userId, organization, membership.Role, membership.SpendingLimit, null);
    }

    public async Task<IReadOnlyList<BuyerMemberSnapshot>> MembershipsAsync(string tenantKey, string userId, CancellationToken cancellationToken)
    {
        var key = $"commerce:memberships:{tenantKey}:{userId}";
        if (cache.TryGetValue(key, out IReadOnlyList<BuyerMemberSnapshot>? cached) && cached is not null)
            return cached;
        var memberships = await organizations.ListMembershipsOfUserAsync(tenantKey, userId, cancellationToken);
        var seconds = Math.Clamp(options.Value.MembershipCacheSeconds, 0, 60);
        if (seconds > 0) // 0 turns the cache off
            cache.Set(key, memberships, TimeSpan.FromSeconds(seconds));
        return memberships;
    }

    /// <summary>Drops a person's cached memberships on this pod (called after an operator changes them).</summary>
    public void Forget(string tenantKey, string userId) => cache.Remove($"commerce:memberships:{tenantKey}:{userId}");

    public static IResult Problem(string error) => Results.Problem(
        statusCode: error == "organization_required" ? StatusCodes.Status400BadRequest
            : error is "organization_inactive" or "role_cannot_buy" or "mfa_required" ? StatusCodes.Status403Forbidden
            : StatusCodes.Status404NotFound,
        extensions: new Dictionary<string, object?> { ["errorCode"] = error });
}
