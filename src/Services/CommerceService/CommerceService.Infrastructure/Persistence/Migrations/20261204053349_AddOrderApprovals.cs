using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ApprovalStatus",
                table: "commerce_orders",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "not_required");

            migrationBuilder.AddColumn<int>(
                name: "RequiredApprovals",
                table: "commerce_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "commerce_order_approvals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApproverUserId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Decision = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_order_approvals", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_order_approvals_TenantKey_OrderId_ApproverUserId",
                table: "commerce_order_approvals",
                columns: new[] { "TenantKey", "OrderId", "ApproverUserId" },
                unique: true);

            migrationBuilder.EnableTenantRls("commerce_order_approvals", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantRls("commerce_order_approvals");

            migrationBuilder.DropTable(
                name: "commerce_order_approvals");

            migrationBuilder.DropColumn(
                name: "ApprovalStatus",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "RequiredApprovals",
                table: "commerce_orders");
        }
    }
}
