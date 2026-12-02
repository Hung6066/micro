using His.Hope.CommerceService.Application.Orders;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

/// <summary>
/// Applies ManufacturingService facts to Commerce. Manufacturing owns the product master
/// (SKU, name, base UOM, active) and the stock reservation; Commerce owns selling data
/// (price, images, description) and the commercial order status.
/// </summary>
public sealed class PostgresCommerceManufacturingSync(
    IDbContextFactory<CommerceDbContext> dbFactory,
    ICommerceNotificationPersistence notifications) : ICommerceManufacturingSync
{
    public async Task<IReadOnlyList<CommerceManufacturingProductSnapshot>> GetManufacturingProductsAsync(
        string tenantKey,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.ManufacturingProducts.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey)
            .OrderBy(x => x.Sku)
            .ToListAsync(cancellationToken);
        return rows.Select(x => new CommerceManufacturingProductSnapshot(
            x.TenantKey, x.Sku, x.ManufacturingProductId, x.Name, x.BaseUomCode, x.Active, x.UpdatedAt)).ToArray();
    }

    public async Task ApplyProductChangedAsync(
        CommerceManufacturingProductSnapshot product,
        CancellationToken cancellationToken = default)
    {
        var sku = product.Sku.Trim().ToUpperInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.ManufacturingProducts
            .SingleOrDefaultAsync(x => x.TenantKey == product.TenantKey && x.Sku == sku, cancellationToken);
        if (row is null)
        {
            row = new CommerceManufacturingProductEntity { TenantKey = product.TenantKey, Sku = sku };
            db.ManufacturingProducts.Add(row);
        }
        else if (row.UpdatedAt > ToDbPrecision(product.UpdatedAt))
        {
            return; // An older fact arrived late; keep the newer state.
        }

        row.ManufacturingProductId = product.ManufacturingProductId;
        row.Name = product.Name.Trim();
        row.BaseUomCode = product.BaseUomCode.Trim().ToLowerInvariant();
        row.Active = product.Active;
        row.UpdatedAt = ToDbPrecision(product.UpdatedAt);

        if (!product.Active)
        {
            // The factory retired the SKU: stop selling it. Re-activation stays an operator decision.
            var selling = await db.Products
                .Where(x => x.TenantKey == product.TenantKey && x.Sku.ToUpper() == sku && x.IsActive)
                .ToListAsync(cancellationToken);
            foreach (var item in selling)
                item.IsActive = false;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<CommerceOrderView?> ApplyAllocationResultAsync(
        string tenantKey,
        Guid orderId,
        string fulfillmentStatus,
        string? reason,
        DateTimeOffset occurredAt,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var order = await db.Orders.Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == orderId && x.TenantKey == tenantKey, cancellationToken);
        if (order is null)
            return null;
        occurredAt = ToDbPrecision(occurredAt);
        if (order.FulfillmentUpdatedAt is { } applied && applied >= occurredAt)
            return null; // Duplicate or stale result.

        order.FulfillmentStatus = fulfillmentStatus;
        order.FulfillmentReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()[..Math.Min(reason.Trim().Length, 100)];
        order.FulfillmentUpdatedAt = occurredAt;
        await db.SaveChangesAsync(cancellationToken);

        var (title, message) = fulfillmentStatus == CommerceFulfillmentStatuses.Allocated
            ? ("Đơn hàng đã được nhà máy giữ hàng",
               $"Đơn #{order.Id.ToString()[..8]} đã có đủ hàng và đang chờ xử lý giao.")
            : ("Đơn hàng chưa thể đáp ứng",
               $"Đơn #{order.Id.ToString()[..8]} chưa giữ được hàng ({ReasonText(reason)}). Nhân viên sẽ liên hệ với bạn.");
        await notifications.SaveNotificationAsync(
            new CommerceNotificationSnapshot(Guid.NewGuid(), tenantKey, order.BuyerUserId, title, message, DateTimeOffset.UtcNow, false),
            cancellationToken);

        return new CommerceOrderView(
            order.Id, order.TenantKey, order.BuyerUserId, order.Status, order.TotalAmount, order.CreatedAt,
            order.Lines.Select(line => new CommerceOrderLineSnapshot(line.ProductId, line.Sku, line.Name, line.Quantity, line.UnitPrice,
                string.IsNullOrEmpty(line.Uom) ? null : line.Uom)).ToArray(),
            order.FulfillmentStatus, order.FulfillmentReason, order.FulfillmentUpdatedAt);
    }

    /// <summary>
    /// PostgreSQL timestamptz keeps microseconds while .NET keeps 100 ns ticks; compare and store at the
    /// database precision so a replayed event is recognised as equal, not newer.
    /// </summary>
    private static DateTimeOffset ToDbPrecision(DateTimeOffset value) =>
        new(value.Ticks - value.Ticks % 10, value.Offset);

    private static string ReasonText(string? reason) => reason switch
    {
        "insufficient_atp" => "không đủ tồn kho",
        "product_not_found" => "sản phẩm chưa có trong danh mục nhà máy",
        "product_inactive" => "sản phẩm đã ngừng sản xuất",
        "uom_conversion_missing" => "chưa cấu hình quy đổi đơn vị",
        _ => reason ?? "lý do khác",
    };
}

internal sealed class InMemoryCommerceManufacturingSync : ICommerceManufacturingSync
{
    public Task<IReadOnlyList<CommerceManufacturingProductSnapshot>> GetManufacturingProductsAsync(string tenantKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CommerceManufacturingProductSnapshot>>([]);

    public Task ApplyProductChangedAsync(CommerceManufacturingProductSnapshot product, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<CommerceOrderView?> ApplyAllocationResultAsync(string tenantKey, Guid orderId, string fulfillmentStatus, string? reason, DateTimeOffset occurredAt, CancellationToken cancellationToken = default) =>
        Task.FromResult<CommerceOrderView?>(null);
}
