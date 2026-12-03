using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddManufacturingListPagingIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_supplier_rfqs_list_order",
                table: "manufacturing_supplier_rfqs",
                columns: new[] { "tenant_key", "created_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_quality_inspections_list_order",
                table: "manufacturing_quality_inspections",
                columns: new[] { "tenant_key", "inspected_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_purchase_orders_list_order",
                table: "manufacturing_purchase_orders",
                columns: new[] { "tenant_key", "ordered_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_production_orders_list_order",
                table: "manufacturing_production_orders",
                columns: new[] { "tenant_key", "created_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_production_batches_list_order",
                table: "manufacturing_production_batches",
                columns: new[] { "tenant_key", "created_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_product_specifications_list_order",
                table: "manufacturing_product_specifications",
                columns: new[] { "tenant_key", "created_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_lots_list_order",
                table: "manufacturing_lots",
                columns: new[] { "tenant_key", "created_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_inventory_transactions_list_order",
                table: "manufacturing_inventory_transactions",
                columns: new[] { "tenant_key", "occurred_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_deviations_list_order",
                table: "manufacturing_deviations",
                columns: new[] { "tenant_key", "created_at", "id" },
                descending: new[] { false, true, false });

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_capas_list_order",
                table: "manufacturing_capas",
                columns: new[] { "tenant_key", "created_at", "id" },
                descending: new[] { false, true, false });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_manufacturing_supplier_rfqs_list_order",
                table: "manufacturing_supplier_rfqs");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_quality_inspections_list_order",
                table: "manufacturing_quality_inspections");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_purchase_orders_list_order",
                table: "manufacturing_purchase_orders");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_production_orders_list_order",
                table: "manufacturing_production_orders");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_production_batches_list_order",
                table: "manufacturing_production_batches");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_product_specifications_list_order",
                table: "manufacturing_product_specifications");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_lots_list_order",
                table: "manufacturing_lots");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_inventory_transactions_list_order",
                table: "manufacturing_inventory_transactions");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_deviations_list_order",
                table: "manufacturing_deviations");

            migrationBuilder.DropIndex(
                name: "ix_manufacturing_capas_list_order",
                table: "manufacturing_capas");
        }
    }
}
