using His.Hope.CommerceService.Application;
using His.Hope.CommerceService.Infrastructure.Observability;
using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

internal static class CommerceOrderEndpoints
{
    public static void MapCommerceOrderQueryEndpoints(this RouteGroupBuilder commerce)
    {
        var orders = commerce.MapGroup("/orders");

        orders.MapGet("/", async (
            HttpContext context,
            ICommerceOrderPersistence orderPersistence,
            CommerceBuyerContextResolver buyers,
            int? page,
            int? pageSize,
            string? status,
            string? search,
            DateTimeOffset? from,
            DateTimeOffset? to) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var portalClass = context.User.GetPortalClass();
            var buyerOnly = !string.Equals(portalClass, "operator", StringComparison.OrdinalIgnoreCase);
            var scope = CommerceRecordScope.Everything;
            if (buyerOnly)
            {
                var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
                if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
                // A company sees all its orders; a person sees their own (only personal ones once companies are on).
                scope = buyer.Organization is { } organization
                    ? new CommerceRecordScope(null, organization.Id, false)
                    : new CommerceRecordScope(userId, null, buyers.Enabled);
            }
            var (current, size) = CommercePaging.Normalize(page, pageSize);
            if ((search?.Length ?? 0) > 100 || (status?.Length ?? 0) > 40)
                return CommerceProblem(StatusCodes.Status400BadRequest, "invalid_filter");
            var filter = new CommerceOrderFilter(status, search, from, to);
            // One extra row tells whether another page exists without a COUNT over the table.
            var rows = await orderPersistence.GetOrdersFilteredPageAsync(
                tenantKey,
                scope,
                filter,
                (current - 1) * size,
                size + 1,
                context.RequestAborted);
            return Results.Ok(new
            {
                items = rows.Take(size).Select(ToOrderDto).ToArray(),
                page = current,
                pageSize = size,
                hasMore = rows.Count > size,
            });
        })
        .RequireAuthorization(AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        orders.MapGet("/{orderId:guid}", async (
            Guid orderId,
            HttpContext context,
            ICommerceOrderPersistence orderPersistence,
            CommerceBuyerContextResolver buyers) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var order = await orderPersistence.GetOrderAsync(orderId, tenantKey, context.RequestAborted);
            if (order is null)
                return CommerceProblem(StatusCodes.Status404NotFound, "not_found");

            var portalClass = context.User.GetPortalClass();
            if (!string.Equals(portalClass, "operator", StringComparison.OrdinalIgnoreCase))
            {
                var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
                if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
                var scope = buyer.Organization is { } organization
                    ? new CommerceRecordScope(null, organization.Id, false)
                    : new CommerceRecordScope(userId, null, buyers.Enabled);
                if (!scope.Includes(order.BuyerUserId, order.OrganizationId))
                    return Results.Forbid();
            }

            return Results.Ok(ToOrderDto(order));
        })
        .RequireAuthorization(AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        orders.MapPatch("/{orderId:guid}/status", async (
            Guid orderId,
            HttpContext context,
            ICommerceOrderPersistence orderPersistence,
            ICommerceNotificationPersistence notificationPersistence,
            UpdateOrderStatusRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();

            var existingOrder = await orderPersistence.GetOrderAsync(orderId, tenantKey, context.RequestAborted);
            if (existingOrder is null)
                return CommerceProblem(StatusCodes.Status404NotFound, "not_found");

            var normalizedStatus = CommerceOrderStatusPolicy.Normalize(request.Status);
            if (!CommerceOrderStatusPolicy.CanOperatorTransition(existingOrder.Status, normalizedStatus))
                return CommerceProblem(StatusCodes.Status409Conflict, "invalid_status_transition");

            var order = await orderPersistence.UpdateOrderStatusAsync(
                orderId,
                tenantKey,
                request.Status,
                existingOrder.Status,
                context.User.GetUserId(),
                context.RequestAborted);
            if (order is null)
                return CommerceProblem(StatusCodes.Status404NotFound, "not_found");
            CommerceMetrics.RecordOrderStatusChanged(order.Status);
            await notificationPersistence.SaveNotificationAsync(
                new CommerceNotificationSnapshot(Guid.NewGuid(), order.TenantKey, order.BuyerUserId, "Order updated",
                    $"Order {order.Id.ToString()[..8]} is now {order.Status}.", DateTimeOffset.UtcNow, false),
                context.RequestAborted);
            return Results.Ok(ToOrderDto(order));
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);
    }

    public static void MapCommerceOrderCreationEndpoint(this RouteGroupBuilder commerce)
    {
        commerce.MapPost("/orders", async (
            HttpContext context,
            CommerceStore store,
            ICommerceOrderPersistence orderPersistence,
            ICommerceCartPersistence cartPersistence,
            ICommerceProfilePersistence profilePersistence,
            ICommerceCatalogPersistence catalogPersistence,
            His.Hope.CommerceService.Application.Pricing.CommercePricingPolicy pricing,
            Microsoft.Extensions.Options.IOptions<His.Hope.CommerceService.Application.Pricing.CommerceShippingOptions> shipping,
            CommerceBuyerContextResolver buyers,
            His.Hope.CommerceService.Application.Organizations.ICommerceOrganizationPersistence organizations,
            [Microsoft.AspNetCore.Mvc.FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CreateOrderRequest? request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            if (buyer.IsOrganization && !buyer.OrganizationActive) return CommerceBuyerContextResolver.Problem("organization_inactive");
            if (!buyer.CanBuy) return CommerceBuyerContextResolver.Problem("role_cannot_buy");

            if (!CommerceIdempotency.TryNormalizeKey(
                    context.Request.Headers[CommerceIdempotency.HeaderName].FirstOrDefault(), out var idempotencyKey))
                return CommerceProblem(StatusCodes.Status400BadRequest, "invalid_idempotency_key");
            Guid? orderId = idempotencyKey is null
                ? null
                : CommerceIdempotency.DeriveId("order", tenantKey, buyer.CartOwnerKey, idempotencyKey);

            // A retried checkout (same key) answers with the order the first call placed; it must
            // not price the cart again or publish a second OrderPlaced event.
            if (orderId is not null &&
                await FindOwnOrderAsync(orderPersistence, orderId.Value, tenantKey, userId, context.RequestAborted) is { } replay)
            {
                context.Response.Headers["Idempotent-Replayed"] = "true";
                CommerceMetrics.RecordOrderReplay();
                return Results.Ok(replay);
            }

            // An empty cart is the first answer, before any delivery detail is checked.
            var persistedCart = await cartPersistence.GetCartAsync(tenantKey, buyer.CartOwnerKey, context.RequestAborted);
            if (persistedCart.Lines.Count == 0)
            {
                CommerceMetrics.RecordOrderRejected("cart_empty");
                return CommerceProblem(StatusCodes.Status400BadRequest, "cart_empty");
            }
            var destination = await CommerceCheckoutRules.DestinationAsync(request?.ShippingAddressId, request?.DeliveryAddress, request?.Province,
                buyer, organizations, tenantKey, context.RequestAborted);
            if (destination.Error is not null) return CommerceProblem(StatusCodes.Status400BadRequest, destination.Error);
            var deliveryAddress = destination.Address;
            // The buyer confirms the order knowing the terms, the payment method and (below) the shipping fee.
            if (request?.AcceptTerms != true || string.IsNullOrWhiteSpace(request.TermsVersion) || request.TermsVersion.Trim().Length > 30)
                return CommerceProblem(StatusCodes.Status400BadRequest, "terms_not_accepted");
            var paymentMethod = (request.PaymentMethod ?? "").Trim().ToLowerInvariant();
            if (!His.Hope.CommerceService.Application.Pricing.CommercePaymentMethods.AllowedFor(buyer.Organization?.PaymentTerms).Contains(paymentMethod))
                return CommerceProblem(StatusCodes.Status400BadRequest, "payment_method_not_allowed");
            var purchase = new CommerceOrderPurchaseDetails(
                (request?.PoNumber ?? "").Trim(),
                deliveryAddress,
                (request?.Note ?? "").Trim());
            if (purchase.PoNumber.Length > 100 || purchase.DeliveryAddress.Length > 500 || purchase.Note.Length > 1000)
                return CommerceProblem(StatusCodes.Status400BadRequest, "purchase_details_too_long");

            var persistedProfile = await profilePersistence.GetProfileAsync(
                tenantKey,
                userId,
                context.User.GetEmail(),
                context.RequestAborted);
            // A company buys at the company's tier, whoever places the order.
            if (buyer.Organization is { } buyingFor)
                persistedProfile = persistedProfile with { PriceTier = buyingFor.PriceTier };
            var persistedProducts = await catalogPersistence.GetProductsAsync(tenantKey, context.RequestAborted);
            if (CommerceOrderAggregate.FindBelowMinimumOrderQuantity(tenantKey, persistedCart, persistedProducts) is { } belowMinimum)
            {
                CommerceMetrics.RecordOrderRejected("below_min_order_qty");
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    detail: $"{belowMinimum.Sku} must be ordered in at least {belowMinimum.MinOrderQty}.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["errorCode"] = "below_min_order_qty",
                        ["sku"] = belowMinimum.Sku,
                        ["minOrderQty"] = belowMinimum.MinOrderQty,
                    });
            }
            var orderAggregate = CommerceOrderAggregate.Create(
                tenantKey,
                userId,
                persistedCart,
                persistedProfile,
                persistedProducts,
                orderId: orderId,
                pricing: pricing,
                purchase: purchase,
                organizationId: buyer.Organization?.Id,
                requiredApprovals: buyer.Organization is { } approvingFor
                    ? total => His.Hope.CommerceService.Application.Organizations.CommerceApprovalRules.RequiredApprovals(total, approvingFor, buyer.SpendingLimit)
                    : null);
            if (orderAggregate is null)
            {
                CommerceMetrics.RecordOrderRejected("cart_empty");
                return (IResult)Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?> { ["errorCode"] = "cart_empty" });
            }

            var orderSnapshot = orderAggregate.Snapshot;
            // Shipping is computed here, never taken from the client, and added to the amount to pay.
            var shippingFee = His.Hope.CommerceService.Application.Pricing.CommerceShipping.FeeFor(
                destination.Province, orderSnapshot.TotalAmount, shipping.Value, orderSnapshot.Currency);
            orderSnapshot = orderSnapshot with
            {
                TotalAmount = orderSnapshot.TotalAmount + shippingFee,
                Delivery = new CommerceOrderDelivery(shippingFee, destination.Province, paymentMethod, request.TermsVersion.Trim()),
            };
            var order = PlacedOrderDto(orderSnapshot, purchase);

            var correlationId = context.Request.Headers[His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Headers.CorrelationId].FirstOrDefault();
            var @event = CommerceOrderEventFactory.Create(order, correlationId);
            // The cart is emptied and the buyer notified in the order's own transaction.
            var placedNotice = new CommerceNotificationSnapshot(
                CommerceIdempotency.DeriveId("order-placed-notice", tenantKey, userId, order.Id.ToString("D")),
                tenantKey, userId, "Order placed",
                $"Order {order.Id.ToString()[..8]} submitted — total {order.TotalAmount:N0} {orderSnapshot.Currency}.",
                DateTimeOffset.UtcNow, false);
            try
            {
                await orderPersistence.SaveOrderAndOutboxAsync(orderSnapshot, @event,
                    new CommerceOrderPlacementEffects(buyer.CartOwnerKey, placedNotice), context.RequestAborted);
            }
            catch (Exception) when (orderId is not null)
            {
                // A concurrent call with the same key committed first; its transaction holds the
                // order and both events, ours rolled back whole.
                var winner = await FindOwnOrderAsync(orderPersistence, orderId.Value, tenantKey, userId, context.RequestAborted);
                if (winner is null)
                    throw;
                context.Response.Headers["Idempotent-Replayed"] = "true";
                CommerceMetrics.RecordOrderReplay();
                return Results.Ok(winner);
            }
            CommerceMetrics.RecordOrderPlaced(orderSnapshot.Currency, orderSnapshot.TotalAmount);
            store.CompleteOrder(order);
            // The order may have stopped at a credit review inside the save transaction: answer with the stored state.
            if (await orderPersistence.GetOrderAsync(order.Id, order.TenantKey, context.RequestAborted) is { } stored && stored.Status != order.Status)
                order = order with { Status = stored.Status };
            return Results.Created($"/api/v1/commerce/orders/{order.Id}", order);
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceOrdersCreate);
    }

    /// <summary>The answer for a just-placed order (before Manufacturing allocates it).</summary>
    internal static OrderDto PlacedOrderDto(CommerceOrderSnapshot orderSnapshot, CommerceOrderPurchaseDetails purchase) => new(
        orderSnapshot.Id,
        orderSnapshot.TenantKey,
        orderSnapshot.BuyerUserId,
        orderSnapshot.Status,
        orderSnapshot.TotalAmount,
        orderSnapshot.CreatedAt,
        orderSnapshot.Lines.Select(line => new OrderLineDto(
            line.ProductId,
            line.Sku,
            line.Name,
            line.Quantity,
            line.UnitPrice,
            line.Uom)).ToArray(),
        CommerceFulfillmentStatuses.AwaitingAllocation,
        null,
        orderSnapshot.Currency,
        orderSnapshot.VatRate,
        orderSnapshot.VatAmount,
        purchase.PoNumber,
        purchase.DeliveryAddress,
        purchase.Note,
        orderSnapshot.OrganizationId,
        orderSnapshot.RequiredApprovals,
        orderSnapshot.RequiredApprovals > 0 ? "pending" : "not_required",
        orderSnapshot.Delivery?.ShippingFee ?? 0m,
        orderSnapshot.Delivery?.Province ?? "",
        orderSnapshot.Delivery?.PaymentMethod ?? "",
        orderSnapshot.Delivery?.TermsVersion ?? "");

    private static async Task<OrderDto?> FindOwnOrderAsync(
        ICommerceOrderPersistence orders,
        Guid orderId,
        string tenantKey,
        string userId,
        CancellationToken cancellationToken)
    {
        var order = await orders.GetOrderAsync(orderId, tenantKey, cancellationToken);
        return order is not null && string.Equals(order.BuyerUserId, userId, StringComparison.Ordinal)
            ? ToOrderDto(order)
            : null;
    }

    private static IResult CommerceProblem(int statusCode, string errorCode) =>
        Results.Problem(
            statusCode: statusCode,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });

    internal static OrderDto ToOrderDto(CommerceOrderView order) =>
        new(
            order.Id,
            order.TenantKey,
            order.BuyerUserId,
            order.Status,
            order.TotalAmount,
            order.CreatedAt,
            order.Lines.Select(line => new OrderLineDto(
                line.ProductId,
                line.Sku,
                line.Name,
                line.Quantity,
                line.UnitPrice,
                line.Uom)).ToArray(),
            order.FulfillmentStatus,
            order.FulfillmentReason,
            order.Currency,
            order.VatRate,
            order.VatAmount,
            order.Purchase?.PoNumber ?? "",
            order.Purchase?.DeliveryAddress ?? "",
            order.Purchase?.Note ?? "",
            order.OrganizationId,
            order.RequiredApprovals,
            order.ApprovalStatus,
            order.Delivery?.ShippingFee ?? 0m,
            order.Delivery?.Province ?? "",
            order.Delivery?.PaymentMethod ?? "",
            order.Delivery?.TermsVersion ?? "");
}
