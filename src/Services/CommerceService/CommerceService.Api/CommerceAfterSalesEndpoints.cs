using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Observability;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

public sealed record BuyerCancelOrderRequest(string? Reason);

public sealed record CreateComplaintRequest(Guid? OrderId, string Category, string Message, string? ContactPhone);

public sealed record AnswerComplaintRequest(string Status, string Resolution);

/// <summary>
/// After the order (Bộ Công Thương: the buyer can look an order up, cancel it while it is not confirmed, and complain;
/// complaints are acknowledged and answered): buyer cancellation before Nacoms confirms, buyer complaints and the
/// operator queue that answers them.
/// </summary>
internal static class CommerceAfterSalesEndpoints
{
    /// <summary>Statuses a buyer may still cancel: Nacoms has not confirmed the order yet.</summary>
    public static readonly IReadOnlySet<string> BuyerCancellable = new HashSet<string>(StringComparer.Ordinal) { "pending_approval", "credit_review", "pending" };

    public static void MapCommerceAfterSalesEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapPost("/orders/{orderId:guid}/cancel", async (Guid orderId, HttpContext context, BuyerCancelOrderRequest? request,
            ICommerceOrderPersistence orders, CommerceBuyerContextResolver buyers) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var order = await orders.GetOrderAsync(orderId, tenantKey, context.RequestAborted);
            if (order is null || !await OwnsAsync(context, buyers, tenantKey, userId, order, mustBuy: true)) return Problem(StatusCodes.Status404NotFound, "not_found");
            if (!BuyerCancellable.Contains(order.Status)) return Problem(StatusCodes.Status409Conflict, "order_not_cancellable");

            // Compare-and-swap on the status: an operator confirming at the same moment wins, the buyer gets 409.
            var cancelled = await orders.UpdateOrderStatusAsync(orderId, tenantKey, "cancelled", order.Status, userId, context.RequestAborted);
            if (cancelled is null || cancelled.Status != "cancelled") return Problem(StatusCodes.Status409Conflict, "order_not_cancellable");
            CommerceMetrics.RecordOrderStatusChanged("cancelled_by_buyer");
            return Results.Ok(CommerceOrderEndpoints.ToOrderDto(cancelled));
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerWrite, AuthorizationPolicyNames.Permissions.CommerceOrdersCreate);

        commerce.MapPost("/complaints", async (HttpContext context, CreateComplaintRequest request, ICommerceOrderPersistence orders,
            CommerceBuyerContextResolver buyers) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var category = (request.Category ?? "").Trim().ToLowerInvariant();
            var message = (request.Message ?? "").Trim();
            var phone = (request.ContactPhone ?? "").Trim();
            if (!CommerceComplaintCategories.All.Contains(category) || message.Length is < 10 or > 2000 || phone.Length > 30)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = ["A category and a description of 10 to 2000 characters are required."] });
            Guid? organizationId = null;
            if (request.OrderId is { } orderId)
            {
                var order = await orders.GetOrderAsync(orderId, tenantKey, context.RequestAborted);
                if (order is null || !await OwnsAsync(context, buyers, tenantKey, userId, order, mustBuy: false)) return Problem(StatusCodes.Status404NotFound, "not_found");
                organizationId = order.OrganizationId;
            }
            if (context.RequestServices.GetService<CommerceComplaintStore>() is not { } store) return Problem(StatusCodes.Status503ServiceUnavailable, "complaints_need_database");
            var complaint = await store.CreateAsync(tenantKey, userId, organizationId, request.OrderId, category, message, phone, context.RequestAborted);
            return Results.Created($"/api/v1/commerce/complaints/{complaint.Id}", complaint);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerWrite, AuthorizationPolicyNames.Permissions.CommerceOrdersCreate);

        commerce.MapGet("/complaints", async (HttpContext context, int? page) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            if (context.RequestServices.GetService<CommerceComplaintStore>() is not { } store) return Results.Ok(new { items = Array.Empty<object>() });
            var current = Math.Max(1, page ?? 1);
            return Results.Ok(new { items = await store.ListAsync(tenantKey, userId, null, (current - 1) * 50, 50, context.RequestAborted), page = current });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapGet("/admin/complaints", async (HttpContext context, string? status, int? page) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (context.RequestServices.GetService<CommerceComplaintStore>() is not { } store) return Results.Ok(new { items = Array.Empty<object>() });
            var current = Math.Max(1, page ?? 1);
            var rows = await store.ListAsync(tenantKey, null, status?.Trim().ToLowerInvariant(), (current - 1) * 50, 51, context.RequestAborted);
            return Results.Ok(new { items = rows.Take(50), page = current, hasMore = rows.Count > 50 });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapPost("/admin/complaints/{complaintId:guid}/answer", async (Guid complaintId, HttpContext context, AnswerComplaintRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var status = (request.Status ?? "").Trim().ToLowerInvariant();
            var resolution = (request.Resolution ?? "").Trim();
            if (!CommerceComplaintStatuses.OperatorSettable.Contains(status) || resolution.Length > 2000 ||
                (status != CommerceComplaintStatuses.InProgress && resolution.Length < 5))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["resolution"] = ["Status in_progress, resolved or rejected; resolved/rejected need an answer of 5 to 2000 characters."] });
            if (context.RequestServices.GetService<CommerceComplaintStore>() is not { } store) return Problem(StatusCodes.Status503ServiceUnavailable, "complaints_need_database");
            var answered = await store.AnswerAsync(tenantKey, complaintId, status, resolution, context.User.GetUserId() ?? "operator", context.RequestAborted);
            return answered is null ? Problem(StatusCodes.Status404NotFound, "not_found") : Results.Ok(answered);
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.OperatorFulfill, AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);
    }

    /// <summary>Same visibility rule as reading the order: one's own personal orders, or the orders of one's company.</summary>
    private static async Task<bool> OwnsAsync(HttpContext context, CommerceBuyerContextResolver buyers, string tenantKey, string userId, CommerceOrderView order, bool mustBuy)
    {
        var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
        if (buyer.Error is not null) return false;
        var scope = buyer.Organization is { } organization
            ? new CommerceRecordScope(null, organization.Id, false)
            : new CommerceRecordScope(userId, null, buyers.Enabled);
        // In a company, viewers do not cancel; anyone in it may complain about the company's order.
        return scope.Includes(order.BuyerUserId, order.OrganizationId) && (!mustBuy || buyer.CanBuy);
    }

    private static IResult Problem(int status, string errorCode) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
