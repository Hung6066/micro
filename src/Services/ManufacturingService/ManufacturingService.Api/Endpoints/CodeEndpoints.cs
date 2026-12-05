using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Domain;
using static ManufacturingEndpointHelpers;

/// <summary>
/// International identification: the tenant's GS1 settings (company prefix and GLN), GTIN suggestions for
/// new products, read-only reference code lists, and the optional document number generator.
/// </summary>
internal static class CodeEndpoints
{
    public static RouteGroupBuilder MapCodeEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/gs1/settings", (HttpContext context, IManufacturingCodeStore store) =>
        {
            var tenantKey = TenantClaim(context);
            return string.IsNullOrWhiteSpace(tenantKey) ? Results.Forbid() : Results.Ok(store.GetGs1Settings(tenantKey));
        });

        api.MapPut("/gs1/settings", (UpdateGs1SettingsRequest request, HttpContext context, IManufacturingCodeStore store) =>
        {
            var tenantKey = TenantClaim(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var actor = ManufacturingActorIdentityFilter.ResolveActor(context.User) ?? "unknown";
            var result = store.UpdateGs1Settings(tenantKey, request, actor);
            return result.Error is null ? Results.Ok(result.Settings) : ManufacturingProblem(StatusCodes.Status400BadRequest, result.Error);
        });

        // A proposal only: nothing is reserved until a product is saved with the GTIN.
        api.MapGet("/gs1/gtin-suggestion", (HttpContext context, IManufacturingCodeStore store) =>
        {
            var tenantKey = TenantClaim(context);
            if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
            var result = store.SuggestProductGtin(tenantKey);
            return result.Error is null ? Results.Ok(result.Suggestion) : ManufacturingProblem(StatusCodes.Status409Conflict, result.Error);
        });

        api.MapGet("/reference/unece-units", () => Results.Ok(ToDtos(ReferenceCodes.UneceUnits)));
        api.MapGet("/reference/countries", () => Results.Ok(ToDtos(ReferenceCodes.Countries)));
        api.MapGet("/reference/currencies", () => Results.Ok(ToDtos(ReferenceCodes.Currencies)));

        // One literal route per document type, so each carries the permission of the document it numbers
        // (see ManufacturingWritePermissions).
        foreach (var type in DocumentNumbering.Types)
        {
            var key = type.Key;
            api.MapPost($"/document-numbers/{key}", async (HttpContext context, IManufacturingCodeStore store) =>
            {
                var tenantKey = TenantClaim(context);
                if (string.IsNullOrWhiteSpace(tenantKey)) return Results.Forbid();
                var result = await store.NextDocumentNumberAsync(tenantKey, key, context.RequestAborted);
                return result.Error is null ? Results.Ok(result.Number) : ManufacturingProblem(StatusCodes.Status409Conflict, result.Error);
            });
        }

        return api;
    }

    private static IReadOnlyList<ReferenceCodeDto> ToDtos(IReadOnlyList<ReferenceCode> codes) =>
        codes.Select(x => new ReferenceCodeDto(x.Code, x.Name)).ToList();
}
