using His.Hope.Contracts.Manufacturing;
using Microsoft.AspNetCore.Routing;

/// <summary>
/// Plan 2.1: a GMP-critical decision route that needs an electronic signature (21 CFR Part 11 §11.50,
/// EU GMP Annex 11 §14). <see cref="MeaningOf"/> reads the request body and returns the meaning of the
/// signature ("Released", "Approved" ...), or null when that particular request is not a signed decision
/// (for example a purchase order moved to "Submitted").
/// </summary>
internal sealed record ManufacturingSignatureRequirement(
    string EntityType,
    string Action,
    string EntityRouteParameter,
    IReadOnlyList<string> Meanings,
    Func<object?, string?> MeaningOf);

/// <summary>
/// The routes that need an electronic signature, in one table so it can be reviewed and tested, like
/// <see cref="ManufacturingWritePermissions"/>. <see cref="Apply"/> attaches the requirement to the
/// endpoint; <see cref="ManufacturingElectronicSignatureFilter"/> enforces it.
/// </summary>
internal static class ManufacturingSignatureRequirements
{
    internal const string Released = "Released";
    internal const string Quarantined = "Quarantined";
    internal const string Held = "Held";
    internal const string Rejected = "Rejected";
    internal const string Accepted = "Accepted";
    internal const string Approved = "Approved";
    internal const string Retired = "Retired";
    internal const string Closed = "Closed";
    internal const string Cancelled = "Cancelled";
    internal const string Suspended = "Suspended";
    internal const string Completed = "Completed";

    /// <summary>"METHOD /route-relative-to-/api/v1/manufacturing" to its signature requirement.</summary>
    internal static readonly IReadOnlyDictionary<string, ManufacturingSignatureRequirement> Table =
        new Dictionary<string, ManufacturingSignatureRequirement>(StringComparer.Ordinal)
        {
            // Lot disposition is the QA release decision. "Consumed" is bookkeeping, not a decision.
            ["POST /lots/{lotId:guid}/disposition"] = ByValue("Lot", "lot.disposition", "lotId",
                (LotDispositionRequest r) => r.Disposition,
                ("Released", Released), ("Quarantined", Quarantined), ("Hold", Held), ("Rejected", Rejected)),
            ["POST /quality-samples/{sampleId:guid}/disposition"] = ByValue("QualitySample", "quality-sample.disposition", "sampleId",
                (QualitySampleDispositionRequest r) => r.Disposition,
                ("Accepted", Accepted), ("Rejected", Rejected), ("Hold", Held)),

            ["POST /deviations/{deviationId:guid}/approve"] = Fixed("Deviation", "deviation.approve", "deviationId", Approved),
            ["POST /deviations/{deviationId:guid}/reject"] = Fixed("Deviation", "deviation.reject", "deviationId", Rejected),
            ["POST /deviations/{deviationId:guid}/close"] = Fixed("Deviation", "deviation.close", "deviationId", Closed),
            // Only closing a CAPA is signed; Open -> InProgress -> Verified are progress updates.
            ["POST /capas/{capaId:guid}/status"] = ByValue("Capa", "capa.close", "capaId",
                (UpdateCapaStatusRequest r) => r.Status,
                ("Closed", Closed)),

            ["POST /recipes/{recipeId:guid}/approve"] = Fixed("Recipe", "recipe.approve", "recipeId", Approved),
            ["POST /recipes/{recipeId:guid}/retire"] = Fixed("Recipe", "recipe.retire", "recipeId", Retired),
            ["POST /product-specifications/{specificationId:guid}/approve"] = Fixed("ProductSpecification", "product-specification.approve", "specificationId", Approved),
            ["POST /product-specifications/{specificationId:guid}/retire"] = Fixed("ProductSpecification", "product-specification.retire", "specificationId", Retired),

            // Supplier qualification decisions; Draft -> PendingApproval (submit) and Rejected -> Draft are not.
            ["POST /suppliers/{supplierId:guid}/approval"] = ByValue("Supplier", "supplier.approval", "supplierId",
                (SupplierApprovalRequest r) => r.Status,
                ("Approved", Approved), ("Rejected", Rejected), ("Suspended", Suspended)),
            ["POST /purchase-orders/{purchaseOrderId:guid}/status"] = ByValue("PurchaseOrder", "purchase-order.status", "purchaseOrderId",
                (UpdatePurchaseOrderStatusRequest r) => r.Status,
                ("Approved", Approved), ("Cancelled", Cancelled)),

            ["POST /recall-drills/{drillId:guid}/complete"] = Fixed("RecallDrill", "recall-drill.complete", "drillId", Completed),
        };

    /// <summary>Attaches each table entry to its endpoint under <paramref name="group"/>.</summary>
    internal static RouteGroupBuilder ApplySignatureRequirements(this RouteGroupBuilder group, string prefix)
    {
        ((IEndpointConventionBuilder)group).Finally(builder =>
        {
            if (builder is not RouteEndpointBuilder route) return;
            var method = route.Metadata.OfType<IHttpMethodMetadata>().SelectMany(m => m.HttpMethods).FirstOrDefault();
            if (method is null) return;
            var key = ManufacturingWritePermissions.Key(method, route.RoutePattern.RawText ?? "", prefix);
            if (!Table.TryGetValue(key, out var requirement)) return;
            if (route.RoutePattern.GetParameter(requirement.EntityRouteParameter) is null)
                throw new InvalidOperationException(
                    $"Signature requirement '{key}' names route parameter '{requirement.EntityRouteParameter}', which the route does not have.");
            route.Metadata.Add(requirement);
        });
        return group;
    }

    private static ManufacturingSignatureRequirement Fixed(string entityType, string action, string parameter, string meaning) =>
        new(entityType, action, parameter, [meaning], _ => meaning);

    private static ManufacturingSignatureRequirement ByValue<TRequest>(
        string entityType, string action, string parameter, Func<TRequest, string?> value, params (string Value, string Meaning)[] meanings) =>
        new(entityType, action, parameter, meanings.Select(m => m.Meaning).Distinct().ToArray(), body =>
        {
            if (body is not TRequest request) return null;
            var requested = value(request)?.Trim();
            if (string.IsNullOrEmpty(requested)) return null;
            foreach (var (candidate, meaning) in meanings)
                if (candidate.Equals(requested, StringComparison.OrdinalIgnoreCase)) return meaning;
            return null;
        });
}
