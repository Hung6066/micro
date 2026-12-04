using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrganizationToOrdersAndRfqs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "commerce_rfqs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "commerce_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_commerce_rfqs_TenantKey_OrganizationId_CreatedAt",
                table: "commerce_rfqs",
                columns: new[] { "TenantKey", "OrganizationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_orders_TenantKey_OrganizationId_CreatedAt",
                table: "commerce_orders",
                columns: new[] { "TenantKey", "OrganizationId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_commerce_rfqs_TenantKey_OrganizationId_CreatedAt",
                table: "commerce_rfqs");

            migrationBuilder.DropIndex(
                name: "IX_commerce_orders_TenantKey_OrganizationId_CreatedAt",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                table: "commerce_rfqs");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                table: "commerce_orders");
        }
    }
}
