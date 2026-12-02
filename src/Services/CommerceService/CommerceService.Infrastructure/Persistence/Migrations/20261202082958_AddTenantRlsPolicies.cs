using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// ADR 019 P1: tenant_isolation (and, where the <c>&lt;db&gt;_cross_tenant</c> role exists,
    /// read-only tenant_cross_read) policies on every tenant-scoped Commerce table.
    /// </summary>
    /// <remarks>
    /// Policies only (<see cref="TenantRlsEnforcement.PoliciesOnly"/>): this migration does NOT
    /// enable row-level security, so it cannot lock out a deployment that still runs with
    /// <c>TenantRls:Enabled=false</c>. ENABLE + FORCE (or NO FORCE + DISABLE) is applied after
    /// migrations by <c>MigrateCommerceDatabaseAsync</c> through <see cref="TenantRlsStateApplier"/>
    /// according to <c>TenantRls:Enforce</c>. The list is literal on purpose: a migration must not
    /// change when the model changes later. Commerce keeps the EF default column name
    /// <c>TenantKey</c>.
    /// </remarks>
    public partial class AddTenantRlsPolicies : Migration
    {
        internal const string TenantColumn = "TenantKey";

        internal static readonly string[] TenantScopedTables =
        [
            "commerce_cart_lines",
            "commerce_carts",
            "commerce_manufacturing_products",
            "commerce_notifications",
            "commerce_order_lines",
            "commerce_orders",
            "commerce_products",
            "commerce_profiles",
            "commerce_rfq_lines",
            "commerce_rfqs",
            "commerce_shipments",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantScopedTables)
            {
                migrationBuilder.EnableTenantRls(
                    table,
                    tenantColumn: TenantColumn,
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
