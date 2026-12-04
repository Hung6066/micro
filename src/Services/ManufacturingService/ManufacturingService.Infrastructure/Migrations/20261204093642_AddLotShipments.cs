using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// Plan 2.3: lots shipped to customers, from Commerce.OrderShipped.v1, one row per (order, lot), for the
    /// recall report's "shipped" section. Additive. The table is tenant-scoped, so it gets its
    /// tenant_isolation policy here (policies only; enforcement stays the runtime switch applied by
    /// TenantRlsStateApplier, as in AddRecallDrills).
    /// </summary>
    public partial class AddLotShipments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "manufacturing_lot_shipments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    customer_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    customer_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    buyer_user_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ship_to = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    po_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    shipped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sku = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ordered_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    ordered_uom = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_manufacturing_lot_shipments", x => x.id);
                    table.ForeignKey(
                        name: "FK_manufacturing_lot_shipments_manufacturing_lots_lot_id",
                        column: x => x.lot_id,
                        principalTable: "manufacturing_lots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_lot_shipments_lot_id",
                table: "manufacturing_lot_shipments",
                column: "lot_id");

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_lot_shipments_tenant_key_lot_id",
                table: "manufacturing_lot_shipments",
                columns: new[] { "tenant_key", "lot_id" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_lot_shipments_tenant_key_sales_order_id",
                table: "manufacturing_lot_shipments",
                columns: new[] { "tenant_key", "sales_order_id" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_lot_shipments_tenant_key_shipped_at",
                table: "manufacturing_lot_shipments",
                columns: new[] { "tenant_key", "shipped_at" });

            migrationBuilder.EnableTenantRls(
                "manufacturing_lot_shipments",
                tenantColumn: "tenant_key",
                enforcement: TenantRlsEnforcement.PoliciesOnly);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantRls("manufacturing_lot_shipments");
            migrationBuilder.DropTable(
                name: "manufacturing_lot_shipments");
        }
    }
}
