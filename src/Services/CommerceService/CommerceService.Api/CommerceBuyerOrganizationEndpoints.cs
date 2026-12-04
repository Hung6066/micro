using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

/// <summary>
/// Buyer view of their companies: the company picker and the current company (role, terms, address book).
/// Empty while Commerce:Organizations:Enabled is off.
/// </summary>
internal static class CommerceBuyerOrganizationEndpoints
{
    public static void MapCommerceBuyerOrganizationEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/me/organizations", async (HttpContext context, CommerceBuyerContextResolver buyers, ICommerceOrganizationPersistence store) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            if (!buyers.Enabled) return Results.Ok(new { enabled = false, items = Array.Empty<object>() });

            var memberships = await buyers.MembershipsAsync(tenantKey, userId, context.RequestAborted);
            var items = new List<object>();
            foreach (var membership in memberships)
            {
                var organization = await store.GetAsync(membership.OrganizationId, tenantKey, context.RequestAborted);
                if (organization is null || organization.Status == BuyerOrganizationStatuses.Closed) continue;
                items.Add(new { id = organization.Id, organization.LegalName, organization.Code, organization.Status, membership.Role });
            }
            return Results.Ok(new { enabled = true, items });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceCatalogView);

        commerce.MapGet("/organization", async (HttpContext context, CommerceBuyerContextResolver buyers, ICommerceOrganizationPersistence store) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            if (buyer.Organization is not { } organization) return Results.Ok(new { personal = true });

            var addresses = await store.ListAddressesAsync(organization.Id, tenantKey, includeInactive: false, context.RequestAborted);
            var seesCredit = buyer.Role is BuyerMemberRoles.Admin or BuyerMemberRoles.Approver;
            return Results.Ok(new
            {
                personal = false,
                organization = new
                {
                    organization.Id,
                    organization.Code,
                    organization.LegalName,
                    organization.TaxCode,
                    organization.Status,
                    organization.PriceTier,
                    organization.PaymentTerms,
                    creditLimit = seesCredit ? organization.CreditLimit : null,
                    organization.Currency,
                },
                role = buyer.Role,
                spendingLimit = buyer.SpendingLimit,
                canBuy = buyer.CanBuy,
                mfaRequired = buyers.AdminNeedsMfa(context, buyer),
                addresses,
            });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceCatalogView);
    }
}
