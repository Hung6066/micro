using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using P = His.Hope.SharedKernel.Authorization.HisHopePermissions.Manufacturing;

/// <summary>
/// The permission every Manufacturing write requires, in one table so it can be reviewed and tested.
/// <see cref="Apply"/> adds the policy to each POST/PUT/PATCH/DELETE endpoint of the group; a write route
/// missing from the table fails at startup, so a new endpoint cannot ship without a permission decision.
/// Endpoints that already declare their own permission policy keep it.
/// </summary>
internal static class ManufacturingWritePermissions
{
    /// <summary>Writes every authenticated tenant user may do, with the reason.</summary>
    internal static readonly IReadOnlyDictionary<string, string> AnyAuthenticatedUser = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Every employee confirms they have read the SOP that applies to them.
        ["POST /sop-artifacts/{artifactId:guid}/acknowledge"] = "each employee acknowledges SOPs",
    };

    /// <summary>
    /// Writes that accept any one of several permissions (enforced by <see cref="ManufacturingListHttp.RequireAnyPermission"/>);
    /// the endpoint must declare exactly these codes or startup fails.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> AnyOf = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // Printing the lot list is logged like lots.csv, which inventory or QC may export (plan 2.4).
        ["POST /exports/lots/print-log"] = [P.InventoryManage, P.QualityInspect],
    };

    /// <summary>"METHOD /route-relative-to-/api/v1/manufacturing" to permission code.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Table = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Master data owned by the tenant.
        ["POST /facilities"] = P.MasterDataManage,
        ["PATCH /facilities/{facilityId:guid}"] = P.MasterDataManage,
        ["POST /warehouses"] = P.MasterDataManage,
        ["PATCH /warehouses/{warehouseId:guid}"] = P.MasterDataManage,
        ["POST /storage-locations"] = P.MasterDataManage,
        ["PATCH /storage-locations/{locationId:guid}"] = P.MasterDataManage,
        ["POST /materials"] = P.MasterDataManage,
        ["PATCH /materials/{materialId:guid}"] = P.MasterDataManage,
        ["POST /products"] = P.MasterDataManage,
        ["PATCH /products/{productId:guid}"] = P.MasterDataManage,
        ["POST /products/republish"] = P.MasterDataManage,
        // GS1 company prefix and company GLN of the tenant.
        ["PUT /gs1/settings"] = P.MasterDataManage,

        // Document number generator: each type needs the permission that creates that document.
        ["POST /document-numbers/purchase-order"] = P.ProcurementManage,
        ["POST /document-numbers/supplier-rfq"] = P.ProcurementManage,
        ["POST /document-numbers/production-order"] = P.ProductionPlan,
        ["POST /document-numbers/production-batch"] = P.ProductionExecute,
        ["POST /document-numbers/capa"] = P.QualityInspect,
        ["POST /document-numbers/deviation"] = P.QualityInspect,
        ["POST /outbox/failed/requeue"] = P.MasterDataManage,

        // Units of measure are shared by every tenant: platform administrators only.
        ["POST /uoms"] = P.UomManage,
        ["PATCH /uoms/{uomId:guid}"] = P.UomManage,
        ["POST /uom-conversions"] = P.UomManage,
        ["PATCH /uom-conversions/{conversionId:guid}"] = P.UomManage,

        // Inventory. Releasing or quarantining a lot is a QA decision.
        ["POST /lots"] = P.InventoryManage,
        ["POST /lots/{lotId:guid}/disposition"] = P.QualityApprove,
        ["POST /lots/{lotId:guid}/reservations"] = P.InventoryManage,
        ["POST /reservations/{reservationId:guid}/release"] = P.InventoryManage,
        ["POST /sales/allocations/{sku}"] = P.InventoryManage,

        // Procurement.
        ["POST /suppliers"] = P.ProcurementManage,
        ["PATCH /suppliers/{supplierId:guid}"] = P.ProcurementManage,
        ["POST /suppliers/{supplierId:guid}/certificates"] = P.ProcurementManage,
        ["POST /supplier-rfqs"] = P.ProcurementManage,
        ["POST /supplier-rfqs/{rfqId:guid}/quotations"] = P.ProcurementManage,
        ["POST /supplier-quotations/{quotationId:guid}/status"] = P.ProcurementManage,
        ["POST /purchase-orders"] = P.ProcurementManage,
        ["PUT /purchase-orders/{purchaseOrderId:guid}"] = P.ProcurementManage,
        ["POST /purchase-orders/{purchaseOrderId:guid}/receipts"] = P.ProcurementManage,
        ["POST /purchase-orders/{purchaseOrderId:guid}/receipts/batch"] = P.ProcurementManage,
        ["POST /purchase-orders/{purchaseOrderId:guid}/status"] = P.ProcurementApprove,
        ["POST /suppliers/{supplierId:guid}/approval"] = P.ProcurementApprove,
        ["POST /suppliers/{supplierId:guid}/material-approvals"] = P.ProcurementApprove,

        // Planning.
        ["POST /sales/forecasts"] = P.PlanningManage,
        ["POST /sales/actuals"] = P.PlanningManage,
        ["POST /ml/datasets/{datasetKey}/snapshots"] = P.PlanningManage,

        // Recipes: authors draft and submit, a separate role approves or retires.
        ["POST /recipes"] = P.RecipeManage,
        ["POST /recipes/{recipeId:guid}/submit"] = P.RecipeManage,
        ["POST /recipes/{recipeId:guid}/approve"] = P.RecipeApprove,
        ["POST /recipes/{recipeId:guid}/retire"] = P.RecipeApprove,

        // Production orders are planned; batches are executed on the floor.
        ["POST /production-orders"] = P.ProductionPlan,
        ["POST /production-orders/{orderId:guid}/release"] = P.ProductionPlan,
        ["POST /production-orders/{orderId:guid}/cancel"] = P.ProductionPlan,
        ["POST /production-batches"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/start"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/pause"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/resume"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/complete"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/cancel"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/operations"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/operations/{operationId:guid}/loss-review"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/measurements"] = P.ProductionExecute,
        ["POST /production-batches/{batchId:guid}/cost"] = P.CostManage,
        ["POST /transformations"] = P.ProductionExecute,

        // Quality: inspectors record, QA approves.
        ["POST /quality-inspections"] = P.QualityInspect,
        ["POST /quality-samples"] = P.QualityInspect,
        ["POST /quality-samples/{sampleId:guid}/disposition"] = P.QualityApprove,
        ["POST /inspection-plan-versions"] = P.QualityApprove,
        ["POST /inspection-plan-versions/{planId:guid}/status"] = P.QualityApprove,
        ["POST /product-specifications"] = P.SpecificationApprove,
        ["POST /product-specifications/{specificationId:guid}/approve"] = P.SpecificationApprove,
        ["POST /product-specifications/{specificationId:guid}/retire"] = P.SpecificationApprove,
        ["POST /production-batches/{batchId:guid}/deviations"] = P.QualityInspect,
        ["POST /deviations/{deviationId:guid}/approve"] = P.QualityApprove,
        ["POST /deviations/{deviationId:guid}/reject"] = P.QualityApprove,
        ["POST /deviations/{deviationId:guid}/close"] = P.QualityApprove,
        ["POST /capas"] = P.QualityInspect,
        ["POST /capas/{capaId:guid}/status"] = P.QualityApprove,
        ["POST /supplier-evaluations"] = P.QualityApprove,

        // Recall: QA runs mock recall drills (plan 2.3).
        ["POST /recall-drills"] = P.QualityApprove,
        ["POST /recall-drills/{drillId:guid}/complete"] = P.QualityApprove,

        // Maintenance.
        ["POST /machines"] = P.MaintenanceManage,
        ["PATCH /machines/{machineId:guid}"] = P.MaintenanceManage,
        ["POST /machines/{machineId:guid}/calibrations"] = P.MaintenanceManage,
        ["POST /machines/{machineId:guid}/maintenance"] = P.MaintenanceComplete,
        ["POST /machines/{machineId:guid}/telemetry"] = P.MaintenanceManage,
        ["POST /machines/{machineId:guid}/maintenance-plans"] = P.MaintenanceManage,
        ["POST /maintenance-work-orders/generate"] = P.MaintenanceManage,
        ["POST /machines/{machineId:guid}/maintenance-work-orders"] = P.MaintenanceManage,
        ["POST /machines/{machineId:guid}/maintenance-work-orders/{workOrderId:guid}/complete"] = P.MaintenanceComplete,
        ["POST /machines/{machineId:guid}/downtimes"] = P.MaintenanceManage,
        ["POST /machines/{machineId:guid}/downtimes/{downtimeId:guid}/resolve"] = P.MaintenanceManage,

        // Compliance.
        ["POST /sop-artifacts"] = P.SopApprove,
        ["POST /sop-artifacts/{artifactId:guid}/approve"] = P.SopApprove,
        ["POST /sop-artifacts/{artifactId:guid}/retire"] = P.SopApprove,
        ["POST /business-signatures"] = P.BusinessSign,

        // Print logs (plan 2.3/2.4): printing a document to PDF needs the permission of its CSV export.
        ["POST /exports/production-orders/print-log"] = P.ProductionExecute,
        ["POST /exports/production-batches/print-log"] = P.ProductionExecute,
        ["POST /exports/quality-inspections/print-log"] = P.QualityInspect,
        ["POST /exports/deviations/print-log"] = P.QualityInspect,
        ["POST /exports/capas/print-log"] = P.QualityInspect,
        ["POST /exports/purchase-orders/print-log"] = P.ProcurementManage,
        ["POST /lots/{lotId:guid}/recall-report/print-log"] = P.QualityInspect,
    };

    private static readonly string[] WriteMethods = [HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete];

    /// <summary>Adds the table's permission policy to every write endpoint mapped under <paramref name="group"/>.</summary>
    internal static RouteGroupBuilder Apply(this RouteGroupBuilder group, string prefix)
    {
        // Finally runs after every per-endpoint convention, so explicit policies are already present.
        ((IEndpointConventionBuilder)group).Finally(builder =>
        {
            if (builder is not RouteEndpointBuilder route) return;
            var methods = route.Metadata.OfType<IHttpMethodMetadata>().SelectMany(m => m.HttpMethods).ToArray();
            var method = methods.FirstOrDefault(m => WriteMethods.Contains(m, StringComparer.OrdinalIgnoreCase));
            if (method is null) return;

            var key = Key(method, route.RoutePattern.RawText ?? "", prefix);
            if (AnyAuthenticatedUser.ContainsKey(key)) return;
            if (AnyOf.TryGetValue(key, out var anyOf))
            {
                var declared = route.Metadata.OfType<ManufacturingAnyPermissionMetadata>().LastOrDefault();
                if (declared is null || !declared.PermissionCodes.ToHashSet(StringComparer.Ordinal).SetEquals(anyOf))
                    throw new InvalidOperationException(
                        $"Manufacturing write endpoint '{key}' must call RequireAnyPermission({string.Join(", ", anyOf)}) as declared in {nameof(ManufacturingWritePermissions)}.{nameof(AnyOf)}.");
                return;
            }
            if (!Table.TryGetValue(key, out var permission))
                throw new InvalidOperationException(
                    $"Manufacturing write endpoint '{key}' has no permission in {nameof(ManufacturingWritePermissions)}.");

            var policy = AuthorizationPolicyNames.Permission(permission);
            if (!route.Metadata.OfType<IAuthorizeData>().Any(a => string.Equals(a.Policy, policy, StringComparison.Ordinal)))
                route.Metadata.Add(new AuthorizeAttribute(policy));
        });
        return group;
    }

    internal static string Key(string method, string rawPattern, string prefix)
    {
        var path = rawPattern.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? rawPattern[prefix.Length..] : rawPattern;
        if (!path.StartsWith('/')) path = "/" + path;
        return $"{method.ToUpperInvariant()} {path}";
    }
}
