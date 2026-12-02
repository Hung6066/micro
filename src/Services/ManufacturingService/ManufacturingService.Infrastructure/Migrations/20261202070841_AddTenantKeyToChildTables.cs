using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// ADR 019 §2: child tables carry their own tenant_key (denormalized from the parent) so the
    /// tenant_isolation policy never needs a subquery into the parent table. The column is added
    /// nullable, backfilled from the parent, then made NOT NULL; every new index starts with
    /// tenant_key.
    /// </summary>
    public partial class AddTenantKeyToChildTables : Migration
    {
        private static readonly (string Child, string ParentKey, string Parent)[] Children =
        [
            ("manufacturing_transformation_inputs", "transformation_id", "manufacturing_transformations"),
            ("manufacturing_recipe_components", "recipe_id", "manufacturing_recipes"),
            ("manufacturing_quality_test_results", "quality_inspection_id", "manufacturing_quality_inspections"),
            ("manufacturing_purchase_order_lines", "purchase_order_id", "manufacturing_purchase_orders"),
            ("manufacturing_production_batch_inputs", "production_batch_id", "manufacturing_production_batches"),
            ("manufacturing_operation_executions", "production_batch_id", "manufacturing_production_batches"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (child, _, _) in Children)
            {
                migrationBuilder.AddColumn<string>(
                    name: "tenant_key",
                    table: child,
                    type: "character varying(100)",
                    maxLength: 100,
                    nullable: true);
            }

            foreach (var (child, parentKey, parent) in Children)
            {
                // The backfill reads every tenant. If this migration ever runs after RLS was
                // enforced (FORCE applies to the owner that runs migrations), lift FORCE for the
                // migration transaction only; the helper restores it afterwards.
                migrationBuilder.WithTenantRlsSuspended(
                    [child, parent],
                    $"""
                    UPDATE {child} AS child
                    SET tenant_key = parent.tenant_key
                    FROM {parent} AS parent
                    WHERE child.{parentKey} = parent.id AND child.tenant_key IS NULL
                    """);
                // Every child row has a parent (foreign key), so the backfill is complete.
                migrationBuilder.Sql($"ALTER TABLE {child} ALTER COLUMN tenant_key SET NOT NULL;");
            }

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_transformation_inputs_tenant_key_transformati~",
                table: "manufacturing_transformation_inputs",
                columns: new[] { "tenant_key", "transformation_id" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_recipe_components_tenant_key_recipe_id",
                table: "manufacturing_recipe_components",
                columns: new[] { "tenant_key", "recipe_id" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_quality_test_results_tenant_key_quality_inspe~",
                table: "manufacturing_quality_test_results",
                columns: new[] { "tenant_key", "quality_inspection_id" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_purchase_order_lines_tenant_key_purchase_orde~",
                table: "manufacturing_purchase_order_lines",
                columns: new[] { "tenant_key", "purchase_order_id" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_production_batch_inputs_tenant_key_production~",
                table: "manufacturing_production_batch_inputs",
                columns: new[] { "tenant_key", "production_batch_id" });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_operation_executions_tenant_key_production_ba~",
                table: "manufacturing_operation_executions",
                columns: new[] { "tenant_key", "production_batch_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_manufacturing_transformation_inputs_tenant_key_transformati~",
                table: "manufacturing_transformation_inputs");

            migrationBuilder.DropIndex(
                name: "IX_manufacturing_recipe_components_tenant_key_recipe_id",
                table: "manufacturing_recipe_components");

            migrationBuilder.DropIndex(
                name: "IX_manufacturing_quality_test_results_tenant_key_quality_inspe~",
                table: "manufacturing_quality_test_results");

            migrationBuilder.DropIndex(
                name: "IX_manufacturing_purchase_order_lines_tenant_key_purchase_orde~",
                table: "manufacturing_purchase_order_lines");

            migrationBuilder.DropIndex(
                name: "IX_manufacturing_production_batch_inputs_tenant_key_production~",
                table: "manufacturing_production_batch_inputs");

            migrationBuilder.DropIndex(
                name: "IX_manufacturing_operation_executions_tenant_key_production_ba~",
                table: "manufacturing_operation_executions");

            foreach (var (child, _, _) in Children)
            {
                migrationBuilder.DropColumn(
                    name: "tenant_key",
                    table: child);
            }
        }
    }
}
