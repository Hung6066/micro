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
            int? page,
            int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var portalClass = context.User.GetPortalClass();
            var buyerOnly = !string.Equals(portalClass, "operator", StringComparison.OrdinalIgnoreCase);
            var (current, size) = CommercePaging.Normalize(page, pageSize);
            // One extra row tells whether another page exists without a COUNT over the table.
            var rows = await orderPersistence.GetOrdersPageAsync(
                tenantKey,
                buyerOnly ? userId : null,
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
            ICommerceOrderPersistence orderPersistence) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var order = await orderPersistence.GetOrderAsync(orderId, tenantKey, context.RequestAborted);
            if (order is null)
                return CommerceProblem(StatusCodes.Status404NotFound, "not_found");

            var portalClass = context.User.GetPortalClass();
            if (!string.Equals(portalClass, "operator", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(order.BuyerUserId, userId, StringComparison.OrdinalIgnoreCase))
                return Results.Forbid();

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
            if (!CommerceOrderStatusPolicy.CanTransition(existingOrder.Status, normalizedStatus))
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
            ICommerceNotificationPersistence notificationPersistence,
            ICommerceCatalogPersistence catalogPersistence,
            His.Hope.CommerceService.Application.Pricing.CommercePricingPolicy pricing,
            [Microsoft.AspNetCore.Mvc.FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] CreateOrderRequest? request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            if (!CommerceIdempotency.TryNormalizeKey(
                    context.Request.Headers[CommerceIdempotency.HeaderName].FirstOrDefault(), out var idempotencyKey))
                return CommerceProblem(StatusCodes.Status400BadRequest, "invalid_idempotency_key");
            Guid? orderId = idempotencyKey is null
                ? null
                : CommerceIdempotency.DeriveId("order", tenantKey, userId, idempotencyKey);

            // A retried checkout (same key) answers with the order the first call placed; it must
            // not price the cart again or publish a second OrderPlaced event.
            if (orderId is not null &&
                await FindOwnOrderAsync(orderPersistence, orderId.Value, tenantKey, userId, context.RequestAborted) is { } replay)
            {
                context.Response.Headers["Idempotent-Replayed"] = "true";
                CommerceMetrics.RecordOrderReplay();
                return Results.Ok(replay);
            }

            var purchase = new CommerceOrderPurchaseDetails(
                (request?.PoNumber ?? "").Trim(),
                (request?.DeliveryAddress ?? "").Trim(),
                (request?.Note ?? "").Trim());
            if (purchase.PoNumber.Length > 100 || purchase.DeliveryAddress.Length > 500 || purchase.Note.Length > 1000)
                return CommerceProblem(StatusCodes.Status400BadRequest, "purchase_details_too_long");

            var persistedCart = await cartPersistence.GetCartAsync(tenantKey, userId, context.RequestAborted);
            var persistedProfile = await profilePersistence.GetProfileAsync(
                tenantKey,
                userId,
                context.User.GetEmail(),
                context.RequestAborted);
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
                purchase: purchase);
            if (orderAggregate is null)
            {
                CommerceMetrics.RecordOrderRejected("cart_empty");
                return (IResult)Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?> { ["errorCode"] = "cart_empty" });
            }

            var orderSnapshot = orderAggregate.Snapshot;
            var order = new OrderDto(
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
                purchase.Note);

            var correlationId = context.Request.Headers[His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Headers.CorrelationId].FirstOrDefault();
            var @event = CommerceOrderEventFactory.Create(order, correlationId);
            try
            {
                await orderPersistence.SaveOrderAndOutboxAsync(orderSnapshot, @event, context.RequestAborted);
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
            var notification = store.CompleteOrder(order);
            await notificationPersistence.SaveNotificationAsync(
                new CommerceNotificationSnapshot(notification.Id, notification.TenantKey, notification.UserId, notification.Title, notification.Message, notification.CreatedAt, notification.IsRead),
                context.RequestAborted);
            await cartPersistence.SaveCartAsync(
                new CommerceCartSnapshot(order.TenantKey, order.BuyerUserId, []),
                context.RequestAborted);
            return Results.Created($"/api/v1/commerce/orders/{order.Id}", order);
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceOrdersCreate);
    }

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

    private static OrderDto ToOrderDto(CommerceOrderView order) =>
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
            order.Purchase?.Note ?? "");
}
