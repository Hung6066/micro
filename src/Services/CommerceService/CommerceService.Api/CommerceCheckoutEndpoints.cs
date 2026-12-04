using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Application.Pricing;
using His.Hope.SharedKernel.Authorization;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Api;

/// <summary>Where an order ships: the address text snapshotted on the order and its province (which decides the fee).</summary>
internal sealed record CheckoutDestination(string Address, string Province, string? Error);

internal static class CommerceCheckoutRules
{
    /// <summary>
    /// A company ships to an address from its book (its province is used); anyone else types the address and picks the
    /// province. An address without a known province cannot be priced, so it is refused before the order is placed.
    /// </summary>
    public static async Task<CheckoutDestination> DestinationAsync(
        Guid? shippingAddressId, string? typedAddress, string? typedProvince, CommerceBuyerContext buyer,
        ICommerceOrganizationPersistence organizations, string tenantKey, CancellationToken cancellationToken)
    {
        if (shippingAddressId is { } addressId)
        {
            var book = buyer.Organization is { } organization
                ? await organizations.ListAddressesAsync(organization.Id, tenantKey, includeInactive: false, cancellationToken)
                : [];
            var chosen = book.FirstOrDefault(a => a.Id == addressId && a.Kind == "shipping");
            if (chosen is null) return new CheckoutDestination("", "", "shipping_address_not_found");
            var province = CommerceProvinces.Normalize(chosen.Province) ?? CommerceProvinces.Normalize(typedProvince);
            if (province is null) return new CheckoutDestination("", "", "province_required");
            var text = string.Join(", ", new[] { chosen.Label, chosen.Recipient, chosen.Phone, chosen.Line, chosen.Ward, chosen.Province }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            return new CheckoutDestination(text, province, null);
        }
        var typedProvinceName = CommerceProvinces.Normalize(typedProvince);
        if (typedProvinceName is null) return new CheckoutDestination("", "", "province_required");
        var address = (typedAddress ?? "").Trim();
        if (address.Length < 5) return new CheckoutDestination("", "", "delivery_address_required");
        // The province is part of the address the carrier reads.
        if (!CommerceProvinces.Fold(address).Contains(CommerceProvinces.Fold(typedProvinceName), StringComparison.Ordinal))
            address = $"{address}, {typedProvinceName}";
        return new CheckoutDestination(address, typedProvinceName, null);
    }
}

/// <summary>
/// Before confirming, the buyer sees goods, VAT, the shipping fee for the chosen province and the amount to pay, plus
/// the payment methods open to them (Bộ Công Thương: every cost is shown before the order is placed).
/// </summary>
internal static class CommerceCheckoutEndpoints
{
    public static void MapCommerceCheckoutEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/checkout/provinces", (IOptions<CommerceShippingOptions> shipping) => Results.Ok(new
        {
            items = CommerceProvinces.All,
            local = shipping.Value.LocalProvinces,
            localFee = shipping.Value.LocalFee,
            otherFee = shipping.Value.OtherFee,
            freeFrom = shipping.Value.FreeFrom > 0 ? shipping.Value.FreeFrom : (decimal?)null,
        }))
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceCatalogView);

        commerce.MapPost("/checkout/quote", async (
            HttpContext context,
            CheckoutQuoteRequest? request,
            CommerceBuyerContextResolver buyers,
            ICommerceCartPersistence carts,
            ICommerceProfilePersistence profiles,
            ICommerceCatalogPersistence catalog,
            ICommerceOrganizationPersistence organizations,
            CommercePricingPolicy pricing,
            IOptions<CommerceShippingOptions> shipping) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);

            // The address text is not needed to price: a placeholder satisfies the "typed address" rule.
            var destination = await CommerceCheckoutRules.DestinationAsync(request?.ShippingAddressId, "(quote)", request?.Province,
                buyer, organizations, tenantKey, context.RequestAborted);
            if (destination.Error is not null)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, extensions: new Dictionary<string, object?> { ["errorCode"] = destination.Error });

            var cart = await carts.GetCartAsync(tenantKey, buyer.CartOwnerKey, context.RequestAborted);
            var profile = await profiles.GetProfileAsync(tenantKey, userId, context.User.GetEmail(), context.RequestAborted);
            if (buyer.Organization is { } organization) profile = profile with { PriceTier = organization.PriceTier };
            var priced = CommerceOrderAggregate.Create(tenantKey, userId, cart, profile,
                await catalog.GetProductsAsync(tenantKey, context.RequestAborted), pricing: pricing);
            if (priced is null)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, extensions: new Dictionary<string, object?> { ["errorCode"] = "cart_empty" });

            var snapshot = priced.Snapshot;
            var quote = CommerceShipping.Quote(destination.Province, snapshot.TotalAmount, snapshot.VatAmount, snapshot.Currency,
                shipping.Value, buyer.Organization?.PaymentTerms);
            return Results.Ok(new
            {
                quote.GoodsTotal,
                quote.VatAmount,
                quote.ShippingFee,
                quote.Total,
                quote.Currency,
                quote.Province,
                quote.FreeShippingFrom,
                quote.RemainingForFreeShipping,
                quote.PaymentMethods,
                lines = snapshot.Lines.Select(line => new { line.ProductId, line.Sku, line.Name, line.Quantity, line.UnitPrice, line.Uom, lineTotal = line.UnitPrice * line.Quantity }),
            });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceCatalogView);
    }
}
