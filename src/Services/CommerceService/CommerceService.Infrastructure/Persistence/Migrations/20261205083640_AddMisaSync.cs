using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMisaSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "commerce_misa_item_mappings",
                columns: table => new
                {
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Sku = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ItemCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ItemName = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    UnitName = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    StockCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ItemType = table.Column<int>(type: "integer", nullable: false),
                    SaleAccount = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_misa_item_mappings", x => new { x.TenantKey, x.Sku });
                });

            migrationBuilder.CreateTable(
                name: "commerce_misa_sync_items",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Target = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SourceKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DocumentDate = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DocumentNo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ExternalRef = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_misa_sync_items", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_misa_sync_items_TenantKey_Status_NextAttemptAt",
                table: "commerce_misa_sync_items",
                columns: new[] { "TenantKey", "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_misa_sync_items_TenantKey_Target_Kind_SourceKey",
                table: "commerce_misa_sync_items",
                columns: new[] { "TenantKey", "Target", "Kind", "SourceKey" },
                unique: true);

            migrationBuilder.EnableTenantRls("commerce_misa_sync_items", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
            migrationBuilder.EnableTenantRls("commerce_misa_item_mappings", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "commerce_misa_item_mappings");

            migrationBuilder.DropTable(
                name: "commerce_misa_sync_items");
        }
    }
}
