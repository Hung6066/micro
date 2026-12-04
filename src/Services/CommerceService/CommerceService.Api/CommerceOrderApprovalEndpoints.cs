using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Observability;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

/// <summary>
/// Approvers (admin / approver role) of a buyer company see the orders waiting for them and approve or reject
/// them (step 5 of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md).
/// </summary>
internal static class CommerceOrderApprovalEndpoints
{
    public static void MapCommerceOrderApprovalEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/approvals", async (HttpContext context, CommerceBuyerContextResolver buyers, ICommerceOrderPersistence orders, int? page, int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            if (buyer.Organization is not { } organization || !buyer.CanDecideAnyQuote)
                return Results.Ok(new { items = Array.Empty<object>(), page = 1, pageSize = 0, hasMore = false });

            var (current, size) = CommercePaging.Normalize(page, pageSize);
            // Pending approvals are few; read a bounded window of the company's recent orders.
            var recent = await orders.GetOrdersScopedPageAsync(tenantKey, new CommerceRecordScope(null, organization.Id, false), 0, 500, context.RequestAborted);
            var waiting = recent.Where(order => order.Status == "pending_approval" && order.BuyerUserId != userId).ToArray();
            return Results.Ok(new
            {
                items = waiting.Skip((current - 1) * size).Take(size).Select(order => new
                {
                    order.Id,
                    order.BuyerUserId,
                    order.TotalAmount,
                    order.Currency,
                    order.CreatedAt,
                    order.RequiredApprovals,
                    poNumber = order.Purchase?.PoNumber ?? "",
                    expiresAt = order.CreatedAt.Add(CommerceApprovalRules.Expiry),
                    lines = order.Lines,
                }).ToArray(),
                page = current,
                pageSize = size,
                hasMore = waiting.Length > current * size,
            });
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerRead, AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapPost("/orders/{orderId:guid}/approval", async (Guid orderId, HttpContext context, CommerceBuyerContextResolver buyers, OrderApprovalRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId)) return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            if (buyer.Organization is not { } organization || !buyer.CanDecideAnyQuote || !buyer.OrganizationActive)
                return Problem(StatusCodes.Status403Forbidden, "approver_role_required");

            var decision = (request.Decision ?? "").Trim().ToLowerInvariant();
            if (decision is not ("approve" or "reject"))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["decision"] = ["Decision must be approve or reject."] });
            var comment = (request.Comment ?? "").Trim();
            if (comment.Length > 1000)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["comment"] = ["Comment is limited to 1000 characters."] });

            var approvals = context.RequestServices.GetService<ICommerceOrderApprovalPersistence>();
            if (approvals is null) return Problem(StatusCodes.Status503ServiceUnavailable, "approvals_need_database");
            var (outcome, order) = await approvals.DecideAsync(orderId, tenantKey, organization.Id, userId, decision == "approve", comment, DateTimeOffset.UtcNow, context.RequestAborted);
            CommerceMetrics.RecordOrderStatusChanged("approval_" + outcome.ToString().ToLowerInvariant());
            return outcome switch
            {
                CommerceApprovalOutcome.Recorded or CommerceApprovalOutcome.Placed or CommerceApprovalOutcome.Rejected =>
                    Results.Ok(new { outcome = outcome.ToString().ToLowerInvariant(), status = order?.Status, approvalStatus = order?.ApprovalStatus }),
                CommerceApprovalOutcome.NotFound => Problem(StatusCodes.Status404NotFound, "not_found"),
                CommerceApprovalOutcome.OwnOrder => Problem(StatusCodes.Status403Forbidden, "cannot_approve_own_order"),
                CommerceApprovalOutcome.Expired => Problem(StatusCodes.Status409Conflict, "approval_expired"),
                CommerceApprovalOutcome.AlreadyDecided => Problem(StatusCodes.Status409Conflict, "already_decided"),
                _ => Problem(StatusCodes.Status409Conflict, "order_not_pending_approval"),
            };
        })
        .RequireAuthorization(CommerceAuthorizationPolicies.BuyerWrite, AuthorizationPolicyNames.Permissions.CommerceOrdersCreate);
    }

    private static IResult Problem(int status, string errorCode) =>
        Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
