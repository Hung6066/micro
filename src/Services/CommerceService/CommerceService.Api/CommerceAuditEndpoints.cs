using His.Hope.Authorization;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

/// <summary>Operator read access to the Commerce audit trail (prices, orders, RFQ quotes, buyer profiles).</summary>
internal static class CommerceAuditEndpoints
{
    public static void MapCommerceAuditEndpoints(this RouteGroupBuilder commerce)
    {
        commerce.MapGet("/admin/audit-events", async (
            HttpContext context,
            string? entityType,
            string? entityId,
            string? actor,
            DateTimeOffset? from,
            DateTimeOffset? to,
            int? page,
            int? pageSize) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();
            var size = Math.Clamp(pageSize ?? 50, 1, 200);
            var current = Math.Max(page ?? 1, 1);
            var reader = context.RequestServices.GetService<CommerceAuditReader>();
            var (items, total) = reader is null
                ? (Array.Empty<CommerceAuditEventView>(), 0)
                : await reader.ListAsync(tenantKey, entityType, entityId, actor, from, to, current, size, context.RequestAborted);
            var totalPages = (int)Math.Ceiling(total / (double)size);
            // Same page shape as the Manufacturing audit API, so the operator audit page reads both.
            return Results.Ok(new
            {
                items = items.Select(item => new
                {
                    id = item.Id,
                    actor = item.Actor,
                    occurredAt = item.OccurredAt,
                    entityType = item.EntityType,
                    entityId = item.EntityId,
                    action = item.Action,
                    details = item.CorrelationId is null ? "" : $"correlation {item.CorrelationId}",
                    changes = item.Changes,
                    sequence = item.ChainSequence,
                }),
                totalCount = total,
                page = current,
                pageSize = size,
                totalPages,
                hasNextPage = current < totalPages,
                hasPreviousPage = current > 1,
            });
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersView);

        commerce.MapGet("/admin/audit-events/verify", async (HttpContext context) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();
            var reader = context.RequestServices.GetService<CommerceAuditReader>();
            var result = reader is null
                ? new CommerceAuditVerification(true, 0, null, null)
                : await reader.VerifyAsync(tenantKey, context.RequestAborted);
            return Results.Ok(new
            {
                verified = result.Valid,
                @checked = result.Checked,
                firstBrokenId = result.BrokenAtSequence?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                reason = result.Reason,
            });
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersView);
    }
}
