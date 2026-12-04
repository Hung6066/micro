using His.Hope.CommerceService.Application;
using His.Hope.Authorization;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.SharedKernel.Authorization;

namespace His.Hope.CommerceService.Api;

public sealed record UpsertCommerceProductRequest(
    string Sku,
    string Name,
    string Description,
    decimal UnitPrice,
    decimal WholesaleUnitPrice,
    int MinOrderQty,
    bool SupportsPrivateLabel,
    bool SupportsExport,
    string? Category,
    string? PackSize,
    string? ImageUrl,
    IReadOnlyList<string>? GalleryImageUrls,
    bool IsActive,
    string? SalesUomCode = null,
    CommerceFoodLabel? FoodLabel = null);

/// <summary>A selling product joined with the factory master row it is linked to (by SKU).</summary>
public sealed record CommerceAdminProductDto(
    ProductDto Product,
    bool LinkedToManufacturing,
    string? ManufacturingName,
    string? BaseUomCode,
    bool? ManufacturingActive);

internal static class CommerceCatalogMapping
{
    public static CommerceProductSnapshot ToSnapshot(ProductDto product) =>
        new(product.Id, product.TenantKey, product.Sku, product.Name, product.Description, product.UnitPrice,
            product.WholesaleUnitPrice, product.MinOrderQty, product.SupportsPrivateLabel, product.SupportsExport,
            product.Category, product.PackSize, product.ImageUrl, product.GalleryImageUrls ?? [], product.IsActive,
            product.SalesUomCode, product.Version, product.FoodLabel);

    public static ProductDto ToDto(CommerceProductSnapshot product) =>
        new(product.Id, product.Sku, product.Name, product.Description, product.UnitPrice, product.WholesaleUnitPrice,
            product.MinOrderQty, product.SupportsPrivateLabel, product.SupportsExport, product.TenantKey,
            product.Category, product.PackSize, product.ImageUrl, product.GalleryImageUrls ?? [], product.IsActive,
            product.SalesUomCode, product.Version, product.FoodLabel);
}

/// <summary>
/// Operator catalog management: products buyers see in manufacturing-buyer-app.
/// Images are uploaded through ContentService media (object storage) and referenced here by URL.
/// Products are deactivated, never deleted, because orders, carts and RFQs reference them by id.
/// Standard: ManufacturingService owns SKU, name, base UOM and active; a selling product can only be
/// created for a SKU that exists and is active in the factory master (Commerce's read-only mirror).
/// </summary>
internal static class CommerceCatalogAdminEndpoints
{
    public const int MaxGalleryImages = 8;

    public static void MapCommerceCatalogAdminEndpoints(this RouteGroupBuilder commerce)
    {
        var admin = commerce.MapGroup("/admin/products");

        admin.MapGet("/", async (HttpContext context, ICommerceCatalogPersistence catalog, ICommerceManufacturingSync sync) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();

            var products = await catalog.GetAllProductsAsync(tenantKey, context.RequestAborted);
            var master = (await sync.GetManufacturingProductsAsync(tenantKey, context.RequestAborted))
                .ToDictionary(x => x.Sku, StringComparer.OrdinalIgnoreCase);
            return Results.Ok(new
            {
                manufacturingCatalogSynced = master.Count > 0,
                items = products.Select(product =>
                {
                    master.TryGetValue(product.Sku, out var row);
                    return new CommerceAdminProductDto(
                        CommerceCatalogMapping.ToDto(product), row is not null, row?.Name, row?.BaseUomCode, row?.Active);
                }).ToArray(),
            });
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);

        // Factory master (mirror of ManufacturingService products) for the operator's SKU picker.
        commerce.MapGet("/admin/manufacturing-products", async (HttpContext context, ICommerceManufacturingSync sync) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();
            return Results.Ok(new { items = await sync.GetManufacturingProductsAsync(tenantKey, context.RequestAborted) });
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);

        admin.MapPost("/", async (
            HttpContext context,
            ICommerceCatalogPersistence catalog,
            ICommerceManufacturingSync sync,
            UpsertCommerceProductRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();

            var error = Validate(request);
            if (error is not null)
                return Problem(StatusCodes.Status400BadRequest, error);

            var master = await sync.GetManufacturingProductsAsync(tenantKey, context.RequestAborted);
            var linkError = ValidateManufacturingLink(master, request.Sku, requireSynced: true);
            if (linkError is not null)
                return Problem(StatusCodes.Status409Conflict, linkError);

            var existing = await catalog.GetAllProductsAsync(tenantKey, context.RequestAborted);
            if (existing.Any(product => string.Equals(product.Sku, request.Sku.Trim(), StringComparison.OrdinalIgnoreCase)))
                return Problem(StatusCodes.Status409Conflict, "sku_exists");

            var row = master.First(x => string.Equals(x.Sku, request.Sku.Trim(), StringComparison.OrdinalIgnoreCase));
            // Store the factory's canonical SKU spelling; default the sales unit to the factory base unit.
            var snapshot = ToSnapshot(Guid.NewGuid(), tenantKey, request) with
            {
                Sku = row.Sku,
                SalesUomCode = string.IsNullOrWhiteSpace(request.SalesUomCode)
                    ? row.BaseUomCode
                    : request.SalesUomCode.Trim().ToLowerInvariant(),
            };
            await catalog.SaveProductsAsync([snapshot], context.RequestAborted);
            var dto = CommerceCatalogMapping.ToDto(snapshot);
            return Results.Created($"/api/v1/commerce/admin/products/{dto.Id}", dto);
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);

        admin.MapPut("/{productId:guid}", async (
            Guid productId,
            HttpContext context,
            ICommerceCatalogPersistence catalog,
            ICommerceManufacturingSync sync,
            UpsertCommerceProductRequest request) =>
        {
            var tenantKey = CommerceHttpExtensions.ResolveCommerceTenant(context, isMutation: true);
            if (string.IsNullOrWhiteSpace(tenantKey))
                return Results.Forbid();

            var error = Validate(request);
            if (error is not null)
                return Problem(StatusCodes.Status400BadRequest, error);
            if (!CommerceExpectedVersion.TryParseIfMatch(context.Request.Headers.IfMatch.FirstOrDefault(), out var expectedVersion))
                return Problem(StatusCodes.Status400BadRequest, "invalid_if_match");

            var existing = await catalog.GetAllProductsAsync(tenantKey, context.RequestAborted);
            var current = existing.FirstOrDefault(product => product.Id == productId);
            if (current is null)
                return Problem(StatusCodes.Status404NotFound, "not_found");
            // Stale form: refuse before any other check, with the version the client should reload.
            if (expectedVersion is { } stale && stale != current.Version)
                return Problem(StatusCodes.Status409Conflict, "concurrency_conflict");
            // SKU is the join key for manufacturing, order lines and buyer links: it cannot change.
            if (!string.Equals(current.Sku, request.Sku.Trim(), StringComparison.OrdinalIgnoreCase))
                return Problem(StatusCodes.Status409Conflict, "sku_immutable");

            var master = await sync.GetManufacturingProductsAsync(tenantKey, context.RequestAborted);
            // Activating requires a live factory SKU; edits to an inactive product stay possible.
            if (request.IsActive)
            {
                var linkError = ValidateManufacturingLink(master, current.Sku, requireSynced: false);
                if (linkError is not null)
                    return Problem(StatusCodes.Status409Conflict, linkError);
            }

            var salesUom = !string.IsNullOrWhiteSpace(request.SalesUomCode)
                ? request.SalesUomCode.Trim().ToLowerInvariant()
                : !string.IsNullOrWhiteSpace(current.SalesUomCode)
                    ? current.SalesUomCode
                    : master.FirstOrDefault(x => string.Equals(x.Sku, current.Sku, StringComparison.OrdinalIgnoreCase))?.BaseUomCode ?? "";
            var snapshot = ToSnapshot(productId, tenantKey, request) with { Sku = current.Sku, SalesUomCode = salesUom };
            using (CommerceExpectedVersion.Begin(productId, expectedVersion ?? current.Version))
                await catalog.SaveProductsAsync([snapshot], context.RequestAborted);
            var saved = (await catalog.GetAllProductsAsync(tenantKey, context.RequestAborted)).FirstOrDefault(product => product.Id == productId) ?? snapshot;
            context.Response.Headers.ETag = CommerceExpectedVersion.ETag(saved.Version);
            return Results.Ok(CommerceCatalogMapping.ToDto(saved));
        })
        .RequireAuthorization(
            CommerceAuthorizationPolicies.OperatorFulfill,
            AuthorizationPolicyNames.Permissions.CommerceOrdersUpdate);
    }

    /// <param name="requireSynced">
    /// True: an empty mirror is an error (new products need the factory master).
    /// False: an empty mirror is tolerated so existing products stay editable before the first sync.
    /// </param>
    internal static string? ValidateManufacturingLink(
        IReadOnlyList<CommerceManufacturingProductSnapshot> master,
        string sku,
        bool requireSynced)
    {
        if (master.Count == 0)
            return requireSynced ? "manufacturing_catalog_not_synced" : null;
        var row = master.FirstOrDefault(x => string.Equals(x.Sku, sku.Trim(), StringComparison.OrdinalIgnoreCase));
        if (row is null)
            return "sku_not_in_manufacturing";
        return row.Active ? null : "sku_inactive_in_manufacturing";
    }

    internal static string? Validate(UpsertCommerceProductRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Sku) || request.Sku.Trim().Length > 100)
            return "invalid_sku";
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 500)
            return "invalid_name";
        if ((request.Description ?? "").Trim().Length > 4000)
            return "invalid_description";
        if (request.UnitPrice <= 0 || request.WholesaleUnitPrice < 0 || request.WholesaleUnitPrice > request.UnitPrice)
            return "invalid_price";
        if (request.MinOrderQty < 1 || request.MinOrderQty > 1_000_000)
            return "invalid_min_order_qty";
        if ((request.Category ?? "").Trim().Length > 100 || (request.PackSize ?? "").Trim().Length > 100)
            return "invalid_category_or_pack_size";
        if ((request.SalesUomCode ?? "").Trim().Length > 30)
            return "invalid_sales_uom";
        if (!string.IsNullOrWhiteSpace(request.ImageUrl) && !IsImageUrl(request.ImageUrl))
            return "invalid_image_url";
        var gallery = request.GalleryImageUrls ?? [];
        if (gallery.Count > MaxGalleryImages || gallery.Any(url => !IsImageUrl(url)))
            return "invalid_gallery";
        return null;
    }

    private static bool IsImageUrl(string? value)
    {
        var url = value?.Trim() ?? "";
        return url.Length is > 0 and <= 1000 &&
               Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    private static CommerceProductSnapshot ToSnapshot(Guid id, string tenantKey, UpsertCommerceProductRequest request) =>
        new(
            id,
            tenantKey,
            request.Sku.Trim(),
            request.Name.Trim(),
            (request.Description ?? "").Trim(),
            request.UnitPrice,
            request.WholesaleUnitPrice,
            request.MinOrderQty,
            request.SupportsPrivateLabel,
            request.SupportsExport,
            (request.Category ?? "").Trim(),
            (request.PackSize ?? "").Trim(),
            (request.ImageUrl ?? "").Trim(),
            (request.GalleryImageUrls ?? []).Select(url => url.Trim()).Distinct().ToArray(),
            request.IsActive,
            (request.SalesUomCode ?? "").Trim().ToLowerInvariant(),
            FoodLabel: request.FoodLabel?.Trimmed());

    private static IResult Problem(int statusCode, string errorCode) => Results.Problem(
        statusCode: statusCode,
        extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
