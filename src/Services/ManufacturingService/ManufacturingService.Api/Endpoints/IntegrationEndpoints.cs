using His.Hope.Contracts.Manufacturing;
using His.Hope.AspNetCore.Authentication;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.ServiceDefaults;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Application;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using His.Hope.Authorization;
using His.Hope.Infrastructure.Security;
using His.Hope.Infrastructure.Caching;
using StackExchange.Redis;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Builder;
using static ManufacturingEndpointHelpers;

internal static class IntegrationEndpoints
{
    public static RouteGroupBuilder MapIntegrationEndpoints(this RouteGroupBuilder api)
    {
                
                api.MapGet("/events/receipts", (HttpContext context, string? eventType, int? limit, IManufacturingIntegrationStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    return Results.Ok(store.GetEventReceipts(tenantKey, eventType, limit ?? 25));
                });

                // Plan 3.4: events the outbox dispatcher gave up on (Failed after every attempt), and a
                // way to send them again once the cause (broker, consumer) is fixed. Same permission as
                // re-publishing the product catalog.
                api.MapGet("/outbox/failed", async (HttpContext context, int? limit, IManufacturingIntegrationStore store) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    return Results.Ok(await store.GetFailedOutboxMessagesAsync(tenantKey, limit ?? 50, context.RequestAborted));
                }).RequireAuthorization(AuthorizationPolicyNames.Permission(HisHopePermissions.Manufacturing.MasterDataManage));

                api.MapPost("/outbox/failed/requeue", async (
                    HttpContext context, RequeueOutboxRequest? request, IManufacturingIntegrationStore store, ILoggerFactory loggers) =>
                {
                    var tenantKey = TenantClaim(context);
                    if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                    if (request?.Ids is { Count: > 200 })
                        return ManufacturingProblem(StatusCodes.Status400BadRequest, "too_many_outbox_ids");
                    var requeued = await store.RequeueFailedOutboxMessagesAsync(tenantKey, request?.Ids, context.RequestAborted);
                    loggers.CreateLogger("His.Hope.ManufacturingService.Outbox").LogInformation(
                        "Requeued {Count} failed outbox messages for tenant {TenantKey} ({Scope}) by {Actor}.",
                        requeued, tenantKey, request?.Ids is { Count: > 0 } ? "selected" : "all",
                        ManufacturingActorIdentityFilter.ResolveActor(context.User) ?? "unknown");
                    return Results.Ok(new RequeueOutboxResultDto(requeued));
                });

        return api;
    }
}




