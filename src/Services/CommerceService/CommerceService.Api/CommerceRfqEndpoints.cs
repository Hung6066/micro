using His.Hope.CommerceService.Application;
using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Customer;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

internal static class CommerceRfqEndpoints
{
    public static void MapCommerceRfqEndpoints(this RouteGroupBuilder commerce)
    {
        var rfqs = commerce.MapGroup("/rfqs");

        rfqs.MapPost("/", async (
            HttpContext context,
            ICommerceRfqWorkflow workflow,
            CreateRfqRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            if (!CommerceIdempotency.TryNormalizeKey(
                    context.Request.Headers[CommerceIdempotency.HeaderName].FirstOrDefault(), out var idempotencyKey))
                return Problem(StatusCodes.Status400BadRequest, "invalid_idempotency_key");
            Guid? rfqId = idempotencyKey is null
                ? null
                : CommerceIdempotency.DeriveId("rfq", tenantKey, userId, idempotencyKey);

            CommerceRfqSnapshot? rfq;
            try
            {
                rfq = await workflow.CreateAsync(
                    tenantKey,
                    userId,
                    request.Message,
                    request.Lines.Select(line => new CommerceRfqLineSnapshot(line.ProductId, line.Quantity, line.Notes)).ToArray(),
                    context.RequestAborted,
                    rfqId);
            }
            catch (Exception) when (rfqId is not null)
            {
                // A concurrent call with the same key won the insert: answer with its RFQ.
                rfq = await workflow.GetAsync(rfqId.Value, tenantKey, context.RequestAborted);
                if (rfq is null || !string.Equals(rfq.BuyerUserId, userId, StringComparison.Ordinal))
                    throw;
            }
            if (rfq is null)
                return Problem(StatusCodes.Status400BadRequest, "invalid_rfq");
            His.Hope.CommerceService.Infrastructure.Observability.CommerceMetrics.RecordRfqSubmitted();
            return Results.Created($"/api/v1/commerce/rfqs/{rfq.Id}", ToRfqDto(rfq));
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceRfqCreate);

        rfqs.MapGet("/", async (HttpContext context, ICommerceRfqWorkflow workflow, int? page, int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var buyerOnly = !string.Equals(context.User.GetPortalClass(), PortalClassConstants.Operator, StringComparison.OrdinalIgnoreCase);
            var (current, size) = CommercePaging.Normalize(page, pageSize);
            var rows = await workflow.GetPageAsync(tenantKey, buyerOnly ? userId : null, (current - 1) * size, size + 1, context.RequestAborted);
            return Results.Ok(new
            {
                items = rows.Take(size).Select(ToRfqDto).ToArray(),
                page = current,
                pageSize = size,
                hasMore = rows.Count > size,
            });
        })
        .RequireAuthorization(AuthorizationPolicyNames.Permissions.CommerceRfqView);

        rfqs.MapGet("/{rfqId:guid}", async (Guid rfqId, HttpContext context, ICommerceRfqWorkflow workflow) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var rfq = await workflow.GetAsync(rfqId, tenantKey, context.RequestAborted);
            if (rfq is null)
                return Problem(StatusCodes.Status404NotFound, "not_found");

            var isOperator = string.Equals(context.User.GetPortalClass(), PortalClassConstants.Operator, StringComparison.OrdinalIgnoreCase);
            if (!isOperator && !string.Equals(rfq.BuyerUserId, userId, StringComparison.OrdinalIgnoreCase))
                return Results.Forbid();
            return Results.Ok(ToRfqDto(rfq));
        })
        .RequireAuthorization(AuthorizationPolicyNames.Permissions.CommerceRfqView);

        rfqs.MapPatch("/{rfqId:guid}/respond", async (
            Guid rfqId,
            HttpContext context,
            ICommerceRfqWorkflow workflow,
            RespondRfqRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();

            if (request.ValidUntil is { } requestedUntil && requestedUntil <= DateTimeOffset.UtcNow)
                return Problem(StatusCodes.Status400BadRequest, "valid_until_in_past");
            var rfq = await workflow.RespondAsync(rfqId, tenantKey, request.Status, request.QuotedTotal, request.OperatorNotes, request.ValidUntil, context.RequestAborted);
            if (rfq is null)
                return Problem(StatusCodes.Status404NotFound, "not_found");
            His.Hope.CommerceService.Infrastructure.Observability.CommerceMetrics.RecordRfqResponded(rfq.Status);
            return Results.Ok(ToRfqDto(rfq));
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceRfqRespond);

        // Buyer answers an open quote. Accepting after ValidUntil is refused (quote_not_open).
        rfqs.MapPost("/{rfqId:guid}/decision", async (
            Guid rfqId,
            HttpContext context,
            ICommerceRfqWorkflow workflow,
            RfqDecisionRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();
            var existing = await workflow.GetAsync(rfqId, tenantKey, context.RequestAborted);
            if (existing is null || !string.Equals(existing.BuyerUserId, userId, StringComparison.Ordinal))
                return Problem(StatusCodes.Status404NotFound, "not_found");

            var rfq = await workflow.DecideAsync(rfqId, tenantKey, userId, request.Decision, context.RequestAborted);
            if (rfq is null)
                return Problem(StatusCodes.Status409Conflict, "quote_not_open");
            His.Hope.CommerceService.Infrastructure.Observability.CommerceMetrics.RecordRfqResponded("buyer_" + rfq.Status);
            return Results.Ok(ToRfqDto(rfq));
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.BuyerWrite,
            AuthorizationPolicyNames.Permissions.CommerceRfqCreate);
    }

    private static IResult Problem(int statusCode, string errorCode) => Results.Problem(
        statusCode: statusCode,
        extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });

    private static RfqDto ToRfqDto(CommerceRfqSnapshot rfq) =>
        new(rfq.Id, rfq.TenantKey, rfq.BuyerUserId, rfq.Status, rfq.Message, rfq.QuotedTotal, rfq.OperatorNotes,
            rfq.CreatedAt, rfq.RespondedAt, rfq.Lines.Select(line => new RfqLineDto(line.ProductId, line.Quantity, line.Notes)).ToArray(),
            rfq.ValidUntil, rfq.BuyerDecidedAt);
}
