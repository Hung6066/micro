using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// ADR 019 section 2: Commerce child tables carry their own TenantKey (denormalized from the
    /// parent) so the tenant_isolation policy never needs a subquery into the parent table. The
    /// column is added nullable, backfilled from the parent, then made NOT NULL; the new indexes
    /// start with TenantKey.
    /// </summary>
    public partial class AddTenantKeyToChildTables : Migration
    {
        private static readonly (string Child, string ParentKey, string Parent)[] Children =
        [
            ("commerce_order_lines", "OrderId", "commerce_orders"),
            ("commerce_rfq_lines", "RfqId", "commerce_rfqs"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (child, _, _) in Children)
            {
                migrationBuilder.AddColumn<string>(
                    name: "TenantKey",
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
                    SET "TenantKey" = parent."TenantKey"
                    FROM {parent} AS parent
                    WHERE child."{parentKey}" = parent."Id" AND child."TenantKey" IS NULL
                    """);
                // Every child row has a parent (cascading foreign key), so the backfill is complete.
                migrationBuilder.Sql($"ALTER TABLE {child} ALTER COLUMN \"TenantKey\" SET NOT NULL;");
            }

            migrationBuilder.CreateIndex(
                name: "IX_commerce_rfq_lines_TenantKey_RfqId",
                table: "commerce_rfq_lines",
                columns: new[] { "TenantKey", "RfqId" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_order_lines_TenantKey_OrderId",
                table: "commerce_order_lines",
                columns: new[] { "TenantKey", "OrderId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_commerce_rfq_lines_TenantKey_RfqId",
                table: "commerce_rfq_lines");

            migrationBuilder.DropIndex(
                name: "IX_commerce_order_lines_TenantKey_OrderId",
                table: "commerce_order_lines");

            foreach (var (child, _, _) in Children)
            {
                migrationBuilder.DropColumn(
                    name: "TenantKey",
                    table: child);
            }
        }
    }
}
