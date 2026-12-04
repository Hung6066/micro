using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCheckoutDeliveryComplaintsAndFoodLabel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FoodLabelJson",
                table: "commerce_products",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PaymentMethod",
                table: "commerce_orders",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<decimal>(
                name: "ShippingFee",
                table: "commerce_orders",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "ShippingProvince",
                table: "commerce_orders",
                type: "character varying(60)",
                maxLength: 60,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TermsVersion",
                table: "commerce_orders",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "commerce_complaints",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    BuyerUserId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: true),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Category = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    ContactPhone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Resolution = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    HandledBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_complaints", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_complaints_TenantKey_BuyerUserId_CreatedAt",
                table: "commerce_complaints",
                columns: new[] { "TenantKey", "BuyerUserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_complaints_TenantKey_Status_CreatedAt",
                table: "commerce_complaints",
                columns: new[] { "TenantKey", "Status", "CreatedAt" });

            migrationBuilder.EnableTenantRls("commerce_complaints", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantRls("commerce_complaints");

            migrationBuilder.DropTable(
                name: "commerce_complaints");

            migrationBuilder.DropColumn(
                name: "FoodLabelJson",
                table: "commerce_products");

            migrationBuilder.DropColumn(
                name: "PaymentMethod",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "ShippingFee",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "ShippingProvince",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "TermsVersion",
                table: "commerce_orders");
        }
    }
}
