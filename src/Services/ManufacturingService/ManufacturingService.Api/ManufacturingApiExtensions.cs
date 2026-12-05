using His.Hope.AspNetCore.Authentication;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.ServiceDefaults;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using His.Hope.Infrastructure.Caching;
using His.Hope.Infrastructure.Security;
using StackExchange.Redis;

public static class ManufacturingApiExtensions
{
    public static void MapManufacturingServiceEndpoints(this WebApplication app)
    {
        const string prefix = "/api/v1/manufacturing";
        var api = app.MapGroup(prefix)
            .RequireAuthorization()
            .RequireTenantContext()
            // Plan 2.6: If-Match / ETag and 409 concurrency_conflict; before the replay filter so a
            // rejected precondition does not consume the idempotency key.
            .AddEndpointFilter<ManufacturingConcurrencyFilter>()
            // Plan 2.1: electronic signature (fresh sign-in + reason) on GMP decision routes; also
            // before the replay filter, so a 428 asking to sign in again keeps the idempotency key usable.
            .AddEndpointFilter<ManufacturingElectronicSignatureFilter>()
            .AddEndpointFilter<MobileOperationReplayFilter>()
            .AddEndpointFilter<ManufacturingActorIdentityFilter>()
            .Apply(prefix)
            .ApplySignatureRequirements(prefix);

        api.MapInventoryEndpoints()
            .MapProductionEndpoints()
            .MapQualityEndpoints()
            .MapProcurementEndpoints()
            .MapMaintenanceEndpoints()
            .MapPlanningEndpoints()
            .MapMasterDataEndpoints()
            .MapCodeEndpoints()
            .MapDashboardEndpoints()
            .MapWorkflowEndpoints()
            .MapIntegrationEndpoints()
            .MapComplianceEndpoints()
            .MapElectronicSignatureEndpoints()
            .MapRecallEndpoints()
            .MapExportEndpoints()
            .MapPrintLogEndpoints()
            .MapAuditEndpoints();
    }
}
