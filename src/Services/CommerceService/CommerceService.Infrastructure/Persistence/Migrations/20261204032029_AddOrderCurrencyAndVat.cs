using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderCurrencyAndVat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Currency",
                table: "commerce_orders",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "VND");

            migrationBuilder.AddColumn<decimal>(
                name: "VatAmount",
                table: "commerce_orders",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VatRate",
                table: "commerce_orders",
                type: "numeric(5,4)",
                precision: 5,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_commerce_orders_TenantKey_BuyerUserId_CreatedAt",
                table: "commerce_orders",
                columns: new[] { "TenantKey", "BuyerUserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_commerce_orders_TenantKey_BuyerUserId_CreatedAt",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "Currency",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "VatAmount",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "VatRate",
                table: "commerce_orders");
        }
    }
}
