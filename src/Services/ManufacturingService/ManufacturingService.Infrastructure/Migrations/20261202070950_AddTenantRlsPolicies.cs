using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// ADR 019 P1: tenant_isolation (and, where the <c>&lt;db&gt;_cross_tenant</c> role exists,
    /// read-only tenant_cross_read) policies on every tenant-scoped Manufacturing table.
    /// </summary>
    /// <remarks>
    /// The policies are created with <see cref="TenantRlsEnforcement.PoliciesOnly"/>: this
    /// migration does NOT enable row-level security. A policy on a table without ENABLE has no
    /// effect, so applying the migration cannot lock out a deployment that still runs with
    /// <c>TenantRls:Enabled=false</c>. Enforcement (ENABLE + FORCE, or NO FORCE + DISABLE) is a
    /// runtime switch applied after migrations by <c>MigrateManufacturingDatabaseAsync</c> through
    /// <see cref="TenantRlsStateApplier"/> according to <c>TenantRls:Enforce</c>.
    /// The list is literal on purpose: a migration must not change when the model changes later.
    /// New tenant-scoped tables get their own EnableTenantRls call in the migration that creates
    /// them; the applier refuses to enforce while any scoped table lacks the policy.
    /// </remarks>
    public partial class AddTenantRlsPolicies : Migration
    {
        internal static readonly string[] TenantScopedTables =
        [
            "manufacturing_audit_events",
            "manufacturing_business_signatures",
            "manufacturing_capas",
            "manufacturing_deviations",
            "manufacturing_entity_status_history",
            "manufacturing_facilities",
            "manufacturing_inbound_receipts",
            "manufacturing_inspection_plan_versions",
            "manufacturing_inventory_transactions",
            "manufacturing_loss_reviews",
            "manufacturing_lot_reservations",
            "manufacturing_lot_status_history",
            "manufacturing_lots",
            "manufacturing_machine_calibrations",
            "manufacturing_machine_downtimes",
            "manufacturing_machine_telemetry",
            "manufacturing_machines",
            "manufacturing_maintenance_plans",
            "manufacturing_maintenance_work_orders",
            "manufacturing_materials",
            "manufacturing_ml_feature_snapshots",
            "manufacturing_mobile_operation_replays",
            "manufacturing_operation_executions",
            "manufacturing_operation_measurements",
            "manufacturing_product_specifications",
            "manufacturing_production_batch_costs",
            "manufacturing_production_batch_inputs",
            "manufacturing_production_batches",
            "manufacturing_production_orders",
            "manufacturing_products",
            "manufacturing_purchase_order_lines",
            "manufacturing_purchase_orders",
            "manufacturing_quality_inspections",
            "manufacturing_quality_samples",
            "manufacturing_quality_test_results",
            "manufacturing_recipe_components",
            "manufacturing_recipes",
            "manufacturing_sales_actuals",
            "manufacturing_sales_forecasts",
            "manufacturing_sop_artifact_acknowledgments",
            "manufacturing_sop_artifacts",
            "manufacturing_storage_locations",
            "manufacturing_supplier_certificates",
            "manufacturing_supplier_evaluations",
            "manufacturing_supplier_material_approvals",
            "manufacturing_supplier_quotations",
            "manufacturing_supplier_rfqs",
            "manufacturing_suppliers",
            "manufacturing_transformation_inputs",
            "manufacturing_transformations",
            "manufacturing_warehouses",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantScopedTables)
            {
                migrationBuilder.EnableTenantRls(
                    table,
                    tenantColumn: "tenant_key",
                    enforcement: TenantRlsEnforcement.PoliciesOnly);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantScopedTables)
                migrationBuilder.DisableTenantRls(table);
        }
    }
}
