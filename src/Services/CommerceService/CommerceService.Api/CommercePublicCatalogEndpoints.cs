using His.Hope.AspNetCore.Tenancy;
using His.Hope.CommerceService.Application.Orders;

namespace His.Hope.CommerceService.Api;

/// <summary>
/// Storefront product as a visitor sees it before signing in: the public retail (list) price only.
/// Wholesale and tier prices stay behind sign-in (<c>GET /api/v1/commerce/products</c>).
/// </summary>
public sealed record PublicProductDto(
    Guid Id,
    string Sku,
    string Name,
    string Description,
    decimal ListUnitPrice,
    int MinOrderQty,
    bool SupportsPrivateLabel,
    bool SupportsExport,
    string Category,
    string PackSize,
    string ImageUrl,
    IReadOnlyList<string> GalleryImageUrls,
    string SalesUomCode,
    His.Hope.CommerceService.Application.Orders.CommerceFoodLabel? FoodLabel = null);

/// <summary>
/// Anonymous storefront catalog. The tenant comes from the request header but only tenants listed
/// in <c>Commerce:PublicCatalogTenants</c> publish a storefront, so the endpoint never becomes a
/// catalog oracle for other tenants. Each request runs in that tenant's scope (ADR 019).
/// </summary>
internal static class CommercePublicCatalogEndpoints
{
    public const string TenantsConfigurationKey = "Commerce:PublicCatalogTenants";

    public static void MapCommercePublicCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var storefront = app.MapGroup("/api/v1/commerce/public")
            .AllowAnonymous()
            .AddEndpointFilter(InPublicTenantScope);

        storefront.MapGet("/products", async (HttpContext context, ICommerceCatalogPersistence catalog) =>
        {
            var tenantKey = ResolvePublicTenant(context);
            if (tenantKey is null)
                return Results.NotFound();

            var products = await LoadAsync(catalog, tenantKey, context.RequestAborted);
            context.Response.Headers.CacheControl = "public, max-age=60";
            return Results.Ok(new { items = products });
        });

        storefront.MapGet("/products/{productId:guid}", async (
            Guid productId,
            HttpContext context,
            ICommerceCatalogPersistence catalog) =>
        {
            var tenantKey = ResolvePublicTenant(context);
            if (tenantKey is null)
                return Results.NotFound();

            var product = (await LoadAsync(catalog, tenantKey, context.RequestAborted))
                .FirstOrDefault(item => item.Id == productId);
            if (product is null)
                return Results.NotFound();

            context.Response.Headers.CacheControl = "public, max-age=60";
            return Results.Ok(product);
        });
    }

    /// <summary>The requested tenant when it publishes a storefront, otherwise null.</summary>
    public static string? ResolvePublicTenant(HttpContext context)
    {
        var requested = context.GetRequestedTenant()?.Trim();
        if (string.IsNullOrWhiteSpace(requested))
            return null;

        var published = context.RequestServices
            .GetRequiredService<IConfiguration>()
            .GetSection(TenantsConfigurationKey)
            .Get<string[]>() ?? [];
        return published.Any(value => string.Equals(value?.Trim(), requested, StringComparison.OrdinalIgnoreCase))
            ? requested
            : null;
    }

    private static async ValueTask<object?> InPublicTenantScope(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var tenantKey = ResolvePublicTenant(context.HttpContext);
        if (tenantKey is null)
            return Results.NotFound();

        using (HisHopeTenantScope.Begin(tenantKey))
            return await next(context);
    }

    private static async Task<IReadOnlyList<PublicProductDto>> LoadAsync(
        ICommerceCatalogPersistence catalog,
        string tenantKey,
        CancellationToken cancellationToken) =>
        (await catalog.GetProductsAsync(tenantKey, cancellationToken))
            .Select(CommerceCatalogMapping.ToDto)
            .Where(product => product.IsActive)
            .OrderBy(product => product.Name)
            .Select(ToPublic)
            .ToArray();

    private static PublicProductDto ToPublic(ProductDto product) =>
        new(
            product.Id,
            product.Sku,
            product.Name,
            product.Description,
            product.UnitPrice,
            product.MinOrderQty,
            product.SupportsPrivateLabel,
            product.SupportsExport,
            product.Category,
            product.PackSize,
            product.ImageUrl,
            product.GalleryImageUrls ?? [],
            product.SalesUomCode,
            product.FoodLabel);
}
