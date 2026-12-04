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
            CommerceBuyerContextResolver buyers,
            CreateRfqRequest request) =>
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
                return Problem(StatusCodes.Status400BadRequest, "invalid_idempotency_key");
            Guid? rfqId = idempotencyKey is null
                ? null
                : CommerceIdempotency.DeriveId("rfq", tenantKey, buyer.CartOwnerKey, idempotencyKey);

            CommerceRfqSnapshot? rfq;
            try
            {
                rfq = await workflow.CreateAsync(
                    tenantKey,
                    userId,
                    request.Message,
                    request.Lines.Select(line => new CommerceRfqLineSnapshot(line.ProductId, line.Quantity, line.Notes)).ToArray(),
                    context.RequestAborted,
                    rfqId,
                    buyer.Organization?.Id);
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

        rfqs.MapGet("/", async (HttpContext context, ICommerceRfqWorkflow workflow, CommerceBuyerContextResolver buyers, int? page, int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var buyerOnly = !string.Equals(context.User.GetPortalClass(), PortalClassConstants.Operator, StringComparison.OrdinalIgnoreCase);
            var (current, size) = CommercePaging.Normalize(page, pageSize);
            var scope = CommerceRecordScope.Everything;
            if (buyerOnly)
            {
                var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
                if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
                scope = buyer.Organization is { } organization
                    ? new CommerceRecordScope(null, organization.Id, false)
                    : new CommerceRecordScope(userId, null, buyers.Enabled);
            }
            var rows = await workflow.GetScopedPageAsync(tenantKey, scope, (current - 1) * size, size + 1, context.RequestAborted);
            return Results.Ok(new
            {
                items = rows.Take(size).Select(ToRfqDto).ToArray(),
                page = current,
                pageSize = size,
                hasMore = rows.Count > size,
            });
        })
        .RequireAuthorization(AuthorizationPolicyNames.Permissions.CommerceRfqView);

        rfqs.MapGet("/{rfqId:guid}", async (Guid rfqId, HttpContext context, ICommerceRfqWorkflow workflow, CommerceBuyerContextResolver buyers) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();

            var rfq = await workflow.GetAsync(rfqId, tenantKey, context.RequestAborted);
            if (rfq is null)
                return Problem(StatusCodes.Status404NotFound, "not_found");

            var isOperator = string.Equals(context.User.GetPortalClass(), PortalClassConstants.Operator, StringComparison.OrdinalIgnoreCase);
            if (!isOperator)
            {
                var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
                if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
                var scope = buyer.Organization is { } organization
                    ? new CommerceRecordScope(null, organization.Id, false)
                    : new CommerceRecordScope(userId, null, buyers.Enabled);
                if (!scope.Includes(rfq.BuyerUserId, rfq.OrganizationId))
                    return Results.Forbid();
            }
            return Results.Ok(ToRfqDto(rfq));
        })
        .RequireAuthorization(AuthorizationPolicyNames.Permissions.CommerceRfqView);

        rfqs.MapPatch("/{rfqId:guid}/respond", async (
            Guid rfqId,
            HttpContext context,
            ICommerceRfqWorkflow workflow,
            His.Hope.CommerceService.Application.Pricing.CommercePricingPolicy pricing,
            RespondRfqRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();

            if (request.ValidUntil is { } requestedUntil && requestedUntil <= DateTimeOffset.UtcNow)
                return Problem(StatusCodes.Status400BadRequest, "valid_until_in_past");
            if (!CommerceExpectedVersion.TryParseIfMatch(context.Request.Headers.IfMatch.FirstOrDefault(), out var expectedVersion))
                return Problem(StatusCodes.Status400BadRequest, "invalid_if_match");
            IReadOnlyDictionary<Guid, decimal>? linePrices = null;
            if (request.LinePrices is { Count: > 0 } prices)
            {
                if (prices.Any(p => p.UnitPrice < 0) || prices.Select(p => p.ProductId).Distinct().Count() != prices.Count)
                    return Problem(StatusCodes.Status400BadRequest, "invalid_line_prices");
                linePrices = prices.ToDictionary(p => p.ProductId, p => p.UnitPrice);
            }
            CommerceRfqSnapshot? rfq;
            try
            {
                using (expectedVersion is { } version ? CommerceExpectedVersion.Begin(rfqId, version) : null)
                    rfq = await workflow.RespondWithLinePricesAsync(rfqId, tenantKey, request.Status, request.QuotedTotal, request.OperatorNotes,
                        request.ValidUntil, linePrices, pricing.Normalize().Currency, context.RequestAborted);
            }
            catch (CommerceQuoteException quoteError)
            {
                return Problem(StatusCodes.Status400BadRequest, quoteError.ErrorCode);
            }
            if (rfq is null)
                return Problem(StatusCodes.Status404NotFound, "not_found");
            // Setting the validity wrote the row again: answer with its current version.
            rfq = await workflow.GetAsync(rfqId, tenantKey, context.RequestAborted) ?? rfq;
            context.Response.Headers.ETag = CommerceExpectedVersion.ETag(rfq.Version);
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
            CommerceBuyerContextResolver buyers,
            RfqDecisionRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            var userId = context.User.GetUserId();
            if (string.IsNullOrWhiteSpace(tenantKey) || string.IsNullOrWhiteSpace(userId))
                return Results.Forbid();
            var buyer = await buyers.ResolveAsync(context, tenantKey, userId, context.RequestAborted);
            if (buyer.Error is not null) return CommerceBuyerContextResolver.Problem(buyer.Error);
            var existing = await workflow.GetAsync(rfqId, tenantKey, context.RequestAborted);
            // Personal RFQs: only the person who asked. Company RFQs: admins/approvers, or the purchaser who asked.
            var allowed = existing is not null && CommerceQuoteOrderEndpoints.CanAct(existing, buyer, userId, buyers.Enabled);
            if (!allowed)
                return Problem(StatusCodes.Status404NotFound, "not_found");

            var rfq = await workflow.DecideAsync(rfqId, tenantKey, existing!.BuyerUserId, request.Decision, context.RequestAborted);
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
            rfq.CreatedAt, rfq.RespondedAt, rfq.Lines.Select(line => new RfqLineDto(line.ProductId, line.Quantity, line.Notes, line.QuotedUnitPrice)).ToArray(),
            rfq.ValidUntil, rfq.BuyerDecidedAt, rfq.Version, rfq.OrderId);
}
