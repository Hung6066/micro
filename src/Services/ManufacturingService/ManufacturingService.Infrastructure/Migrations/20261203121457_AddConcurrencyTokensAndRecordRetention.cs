using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// Plan 2.6 / 2.8. The xmin "columns" are PostgreSQL system columns used as optimistic-
    /// concurrency tokens; Npgsql emits no SQL for them (snapshot only). Soft delete of purchase order
    /// lines and quality test results reuses the existing is_deleted/deleted_at/deleted_by columns;
    /// the unique (inspection, test code) index becomes partial so a replaced result can be kept.
    /// </summary>
    public partial class AddConcurrencyTokensAndRecordRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Databases built from the migrations still carry the original PascalCase index name;
            // the model snapshot uses the snake_case one. Drop whichever exists.
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_manufacturing_quality_test_results_QualityInspectionId_Test~\";");
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_manufacturing_quality_test_results_quality_inspection_id_te~\";");

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_suppliers",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_recipes",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_quality_samples",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_purchase_orders",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_production_orders",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_production_batches",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_product_specifications",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_maintenance_work_orders",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_lots",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_deviations",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "manufacturing_capas",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_quality_test_results_quality_inspection_id_te~",
                table: "manufacturing_quality_test_results",
                columns: new[] { "quality_inspection_id", "test_code" },
                unique: true,
                filter: "is_deleted IS NOT TRUE");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_manufacturing_quality_test_results_quality_inspection_id_te~",
                table: "manufacturing_quality_test_results");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_suppliers");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_recipes");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_quality_samples");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_purchase_orders");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_production_orders");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_production_batches");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_product_specifications");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_maintenance_work_orders");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_lots");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_deviations");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "manufacturing_capas");

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_quality_test_results_quality_inspection_id_te~",
                table: "manufacturing_quality_test_results",
                columns: new[] { "quality_inspection_id", "test_code" },
                unique: true);
        }
    }
}
