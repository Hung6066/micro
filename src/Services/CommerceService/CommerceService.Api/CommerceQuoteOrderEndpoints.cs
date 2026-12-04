using His.Hope.Authorization;
using His.Hope.CommerceService.Application;
using His.Hope.CommerceService.Application.Customer;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Application.Pricing;
using His.Hope.CommerceService.Infrastructure.Observability;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace His.Hope.CommerceService.Api;

/// <summary>
/// An accepted quote with a price on every line becomes an order at the quoted prices (B2B RFQ → order).
/// The order goes through the same company approval and credit checks as a checkout; a quote becomes at most
/// one order (the order id is derived from the quote, and the quote row is locked while it is linked).
/// </summary>
internal static class CommerceQuoteOrderEndpoints
{
    public static void MapCommerceQuoteOrderEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapPost("/rfqs/{rfqId:guid}/order", async (
            Guid rfqId,
            HttpContext context,
            ICommerceRfqWorkflow workflow,
            CommerceBuyerContextResolver buyers,
            ICommerceOrderPersistence orders,
            ICommerceCatalogPersistence catalog,
            ICommerceProfilePersistence profiles,
            ICommerceOrganizationPersistence organizations,
            CommercePricingPolicy pricing,
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CreateOrderRequest? request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            if (buyer.IsOrganization && !buyer.OrganizationActive) return CommerceBuyerContextResolver.Problem("organization_inactive");
            if (!buyer.CanBuy) return CommerceBuyerContextResolver.Problem("role_cannot_buy");

            var quote = await workflow.GetAsync(rfqId, tenantKey, context.RequestAborted);
            if (quote is null || !CanAct(quote, buyer, userId, buyers.Enabled))
                return Problem(StatusCodes.Status404NotFound, "not_found");

            var orderId = OrderIdFor(tenantKey, rfqId);
            if (quote.OrderId is { } placedId)
                return await ReplayAsync(context, orders, placedId, tenantKey);
            if (quote.Status != "accepted")
                return Problem(StatusCodes.Status409Conflict, "quote_not_accepted");
            if (!quote.HasLinePrices)
                return Problem(StatusCodes.Status409Conflict, "quote_has_no_line_prices");
            if (quote.ValidUntil is { } until && until <= DateTimeOffset.UtcNow)
                return Problem(StatusCodes.Status409Conflict, "quote_expired");

            var purchase = await PurchaseDetailsAsync(request, buyer, organizations, tenantKey, context.RequestAborted);
            if (purchase.Error is not null)
                return Problem(StatusCodes.Status400BadRequest, purchase.Error);

            var profile = await profiles.GetProfileAsync(tenantKey, userId, context.User.GetEmail(), context.RequestAborted);
            var products = await catalog.GetAllProductsAsync(tenantKey, context.RequestAborted);
            var cart = new CommerceCartSnapshot(tenantKey, userId,
                quote.Lines.Select(line => new CommerceCartLineSnapshot(line.ProductId, line.Quantity)).ToArray());
            var aggregate = CommerceOrderAggregate.Create(
                tenantKey,
                userId,
                cart,
                profile,
                products,
                orderId: orderId,
                pricing: pricing,
                purchase: purchase.Details,
                organizationId: quote.OrganizationId,
                requiredApprovals: buyer.Organization is { } approvingFor
                    ? total => CommerceApprovalRules.RequiredApprovals(total, approvingFor, buyer.SpendingLimit)
                    : null,
                agreedUnitPrices: quote.Lines.ToDictionary(line => line.ProductId, line => line.QuotedUnitPrice!.Value));
            if (aggregate is null || aggregate.Snapshot.Lines.Count != quote.Lines.Count)
                return Problem(StatusCodes.Status409Conflict, "quote_products_unavailable");

            var snapshot = aggregate.Snapshot;
            var order = CommerceOrderEndpoints.PlacedOrderDto(snapshot, purchase.Details!);
            var correlationId = context.Request.Headers[His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Headers.CorrelationId].FirstOrDefault();
            var notice = new CommerceNotificationSnapshot(
                CommerceIdempotency.DeriveId("order-placed-notice", tenantKey, userId, orderId.ToString("D")),
                tenantKey, userId, "Order placed",
                $"Order {orderId.ToString()[..8]} placed from quote {rfqId.ToString()[..8]} — total {snapshot.TotalAmount:N0} {snapshot.Currency}.",
                DateTimeOffset.UtcNow, false);
            try
            {
                await orders.SaveOrderAndOutboxAsync(snapshot, CommerceOrderEventFactory.Create(order, correlationId),
                    new CommerceOrderPlacementEffects(null, notice, rfqId), context.RequestAborted);
            }
            catch (InvalidOperationException)
            {
                // Another request linked the quote first (or it changed): answer with the order it has, if any.
                var current = await workflow.GetAsync(rfqId, tenantKey, context.RequestAborted);
                return current?.OrderId is { } linked
                    ? await ReplayAsync(context, orders, linked, tenantKey)
                    : Problem(StatusCodes.Status409Conflict, "quote_not_orderable");
            }

            CommerceMetrics.RecordOrderPlaced(snapshot.Currency, snapshot.TotalAmount);
            CommerceMetrics.RecordRfqResponded("ordered");
            if (await orders.GetOrderAsync(orderId, tenantKey, context.RequestAborted) is { } stored)
                return Results.Created($"/api/v1/commerce/orders/{orderId}", CommerceOrderEndpoints.ToOrderDto(stored));
            return Results.Created($"/api/v1/commerce/orders/{orderId}", order);
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceOrdersCreate);
    }

    internal static Guid OrderIdFor(string tenantKey, Guid rfqId) =>
        CommerceIdempotency.DeriveId("rfq-order", tenantKey, "rfq", rfqId.ToString("D"));

    /// <summary>Same rule as answering the quote: the person who asked, or a company admin/approver.</summary>
    internal static bool CanAct(CommerceRfqSnapshot quote, CommerceBuyerContext buyer, string userId, bool organizationsEnabled) =>
        buyer.Organization is { } organization
            ? quote.OrganizationId == organization.Id && buyer.CanBuy &&
              (buyer.CanDecideAnyQuote || string.Equals(quote.BuyerUserId, userId, StringComparison.Ordinal))
            : (quote.OrganizationId is null || !organizationsEnabled) &&
              string.Equals(quote.BuyerUserId, userId, StringComparison.Ordinal);

    private static async Task<IResult> ReplayAsync(HttpContext context, ICommerceOrderPersistence orders, Guid orderId, string tenantKey)
    {
        var existing = await orders.GetOrderAsync(orderId, tenantKey, context.RequestAborted);
        if (existing is null) return Problem(StatusCodes.Status409Conflict, "quote_not_orderable");
        context.Response.Headers["Idempotent-Replayed"] = "true";
        return Results.Ok(CommerceOrderEndpoints.ToOrderDto(existing));
    }

    private static async Task<(CommerceOrderPurchaseDetails? Details, string? Error)> PurchaseDetailsAsync(
        CreateOrderRequest? request, CommerceBuyerContext buyer, ICommerceOrganizationPersistence organizations, string tenantKey, CancellationToken cancellationToken)
    {
        var deliveryAddress = (request?.DeliveryAddress ?? "").Trim();
        if (request?.ShippingAddressId is { } shippingAddressId)
        {
            var book = buyer.Organization is { } organization
                ? await organizations.ListAddressesAsync(organization.Id, tenantKey, includeInactive: false, cancellationToken)
                : [];
            var chosen = book.FirstOrDefault(a => a.Id == shippingAddressId && a.Kind == "shipping");
            if (chosen is null) return (null, "shipping_address_not_found");
            deliveryAddress = string.Join(", ", new[] { chosen.Label, chosen.Recipient, chosen.Phone, chosen.Line, chosen.Ward, chosen.Province }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
        }
        var details = new CommerceOrderPurchaseDetails((request?.PoNumber ?? "").Trim(), deliveryAddress, (request?.Note ?? "").Trim());
        return details.PoNumber.Length > 100 || details.DeliveryAddress.Length > 500 || details.Note.Length > 1000
            ? (null, "purchase_details_too_long")
            : (details, null);
    }

    private static IResult Problem(int status, string errorCode) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
