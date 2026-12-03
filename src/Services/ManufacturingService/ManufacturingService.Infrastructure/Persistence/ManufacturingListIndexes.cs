using Microsoft.EntityFrameworkCore;

/// <summary>
/// Btree indexes matching the server-side paged list order
/// (<c>ManufacturingListQueries</c>: <c>WHERE tenant_key = @t ORDER BY &lt;time&gt; DESC, id</c>),
/// so a page is an index range scan instead of a sort of the tenant's rows.
/// No pg_trgm indexes: the extension needs elevated rights on the shared production Postgres.
/// </summary>
internal static class ManufacturingListIndexes
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        ByCreatedAt<ManufacturingLotEntity>(modelBuilder, "ix_manufacturing_lots_list_order");
        ByCreatedAt<ManufacturingProductionOrderEntity>(modelBuilder, "ix_manufacturing_production_orders_list_order");
        ByCreatedAt<ManufacturingProductionBatchEntity>(modelBuilder, "ix_manufacturing_production_batches_list_order");
        ByCreatedAt<ManufacturingDeviationEntity>(modelBuilder, "ix_manufacturing_deviations_list_order");
        ByCreatedAt<ManufacturingCapaEntity>(modelBuilder, "ix_manufacturing_capas_list_order");
        ByCreatedAt<ManufacturingProductSpecificationEntity>(modelBuilder, "ix_manufacturing_product_specifications_list_order");
        ByCreatedAt<ManufacturingSupplierRfqEntity>(modelBuilder, "ix_manufacturing_supplier_rfqs_list_order");

        modelBuilder.Entity<ManufacturingPurchaseOrderEntity>()
            .HasIndex(x => new { x.TenantKey, x.OrderedAt, x.Id }, "ix_manufacturing_purchase_orders_list_order")
            .IsDescending(false, true, false);
        modelBuilder.Entity<ManufacturingQualityInspectionEntity>()
            .HasIndex(x => new { x.TenantKey, x.InspectedAt, x.Id }, "ix_manufacturing_quality_inspections_list_order")
            .IsDescending(false, true, false);
        modelBuilder.Entity<ManufacturingInventoryTransactionEntity>()
            .HasIndex(x => new { x.TenantKey, x.OccurredAt, x.Id }, "ix_manufacturing_inventory_transactions_list_order")
            .IsDescending(false, true, false);
    }

    private static void ByCreatedAt<T>(ModelBuilder modelBuilder, string name) where T : class =>
        modelBuilder.Entity<T>()
            .HasIndex(["TenantKey", "CreatedAt", "Id"], name)
            .IsDescending(false, true, false);
}
