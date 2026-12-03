using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// Plan 2.3: mock recall drills. One row per drill with who started and completed it, the
    /// server-computed elapsed time and a jsonb snapshot of the recall report at the start. The table
    /// is tenant-scoped, so it gets its tenant_isolation policy here (policies only; enforcement stays
    /// the runtime switch applied by TenantRlsStateApplier, as in AddTenantRlsPolicies).
    /// </summary>
    public partial class AddRecallDrills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "manufacturing_recall_drills",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    sku = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    scenario = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    target_minutes = table.Column<int>(type: "integer", nullable: false),
                    started_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    elapsed_seconds = table.Column<long>(type: "bigint", nullable: true),
                    within_target = table.Column<bool>(type: "boolean", nullable: true),
                    completion_notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    impacted_lot_count = table.Column<int>(type: "integer", nullable: false),
                    customer_order_count = table.Column<int>(type: "integer", nullable: false),
                    report_snapshot = table.Column<string>(type: "jsonb", nullable: false),
                    report_generated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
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
                    table.PrimaryKey("PK_manufacturing_recall_drills", x => x.id);
                    table.ForeignKey(
                        name: "FK_manufacturing_recall_drills_manufacturing_lots_lot_id",
                        column: x => x.lot_id,
                        principalTable: "manufacturing_lots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_recall_drills_lot_id",
                table: "manufacturing_recall_drills",
                column: "lot_id");

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_recall_drills_tenant_key_lot_id_started_at",
                table: "manufacturing_recall_drills",
                columns: new[] { "tenant_key", "lot_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_recall_drills_tenant_key_started_at",
                table: "manufacturing_recall_drills",
                columns: new[] { "tenant_key", "started_at" });

            migrationBuilder.EnableTenantRls(
                "manufacturing_recall_drills",
                tenantColumn: "tenant_key",
                enforcement: TenantRlsEnforcement.PoliciesOnly);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantRls("manufacturing_recall_drills");
            migrationBuilder.DropTable(
                name: "manufacturing_recall_drills");
        }
    }
}
