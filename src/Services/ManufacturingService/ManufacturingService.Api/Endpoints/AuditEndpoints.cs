using His.Hope.Authorization;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.SharedKernel.Authorization;
using static ManufacturingEndpointHelpers;

/// <summary>
/// Plan 2.2: read side of the Manufacturing audit trail (old/new values per change) and the
/// per-tenant hash-chain check. Both are tenant-scoped and need manufacturing.audit.read.
/// </summary>
internal static class AuditEndpoints
{
    private const int DefaultPageSize = 50;

    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/audit-events", async (
            string? entityType, Guid? entityId, string? actor, DateTimeOffset? from, DateTimeOffset? to, int? page, int? pageSize,
            HttpContext context, IManufacturingAuditTrailStore store) =>
        {
            var tenantKey = TenantClaim(context); if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (from is not null && to is not null && from > to)
                return ManufacturingProblem(StatusCodes.Status400BadRequest, "invalid_audit_time_range");
            var query = new ManufacturingAuditEventQuery(
                entityType, entityId, actor, from, to,
                page ?? 1,
                Math.Min(pageSize ?? DefaultPageSize, ManufacturingAuditTrailStore.MaxPageSize));
            return Results.Ok(await store.GetAuditEventsAsync(tenantKey, query, context.RequestAborted));
        }).RequireAuthorization(AuthorizationPolicyNames.Permission(HisHopePermissions.Manufacturing.AuditRead));

        api.MapGet("/audit-events/verify", async (DateTimeOffset? from, DateTimeOffset? to, HttpContext context, IManufacturingAuditTrailStore store) =>
        {
            var tenantKey = TenantClaim(context); if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            if (from is not null && to is not null && from > to)
                return ManufacturingProblem(StatusCodes.Status400BadRequest, "invalid_audit_time_range");
            return Results.Ok(await store.VerifyChainAsync(tenantKey, from, to, context.RequestAborted));
        }).RequireAuthorization(AuthorizationPolicyNames.Permission(HisHopePermissions.Manufacturing.AuditRead));

        return api;
    }
}
