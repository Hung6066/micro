using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// International codes on master data, all nullable and additive: product GTIN (unique per tenant
    /// among live products) and HS code, material GTIN and HS code, facility/warehouse/storage-location
    /// GLN, supplier GLN, and the UN/ECE Rec 20 code of each unit of measure (backfilled below for the
    /// known internal codes; the internal codes kg, g, pcs, ... stay the key). Two new tenant-scoped
    /// tables, manufacturing_tenant_settings (GS1 company prefix and GLN) and
    /// manufacturing_document_sequences, get their tenant_isolation policies here (policies only, as in
    /// AddLotShipments); the new columns on existing tables need no policy change.
    /// </summary>
    public partial class AddInternationalCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "gln",
                table: "manufacturing_warehouses",
                type: "character varying(13)",
                maxLength: 13,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "unece_code",
                table: "manufacturing_uoms",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "gln",
                table: "manufacturing_suppliers",
                type: "character varying(13)",
                maxLength: 13,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "gln",
                table: "manufacturing_storage_locations",
                type: "character varying(13)",
                maxLength: 13,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "gtin",
                table: "manufacturing_products",
                type: "character varying(14)",
                maxLength: 14,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "hs_code",
                table: "manufacturing_products",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "gtin",
                table: "manufacturing_materials",
                type: "character varying(14)",
                maxLength: 14,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "hs_code",
                table: "manufacturing_materials",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "gln",
                table: "manufacturing_facilities",
                type: "character varying(13)",
                maxLength: 13,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "manufacturing_document_sequences",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    document_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    period = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    last_value = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_manufacturing_document_sequences", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "manufacturing_tenant_settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    gs1_company_prefix = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: true),
                    gs1_company_gln = table.Column<string>(type: "character varying(13)", maxLength: 13, nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_manufacturing_tenant_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_products_tenant_key_gtin",
                table: "manufacturing_products",
                columns: new[] { "tenant_key", "gtin" },
                unique: true,
                filter: "gtin IS NOT NULL AND is_deleted IS NOT TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_document_sequences_tenant_key_document_type_p~",
                table: "manufacturing_document_sequences",
                columns: new[] { "tenant_key", "document_type", "period" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_tenant_settings_tenant_key",
                table: "manufacturing_tenant_settings",
                column: "tenant_key",
                unique: true);

            migrationBuilder.EnableTenantRls(
                "manufacturing_tenant_settings",
                tenantColumn: "tenant_key",
                enforcement: TenantRlsEnforcement.PoliciesOnly);
            migrationBuilder.EnableTenantRls(
                "manufacturing_document_sequences",
                tenantColumn: "tenant_key",
                enforcement: TenantRlsEnforcement.PoliciesOnly);

            // UN/ECE Rec 20 codes for the internal unit codes already in use (codes are stored lower case).
            migrationBuilder.Sql("""
                UPDATE manufacturing_uoms SET unece_code = CASE lower(code)
                    WHEN 'kg' THEN 'KGM' WHEN 'g' THEN 'GRM' WHEN 'mg' THEN 'MGM' WHEN 't' THEN 'TNE' WHEN 'tonne' THEN 'TNE'
                    WHEN 'l' THEN 'LTR' WHEN 'ml' THEN 'MLT' WHEN 'm' THEN 'MTR' WHEN 'cm' THEN 'CMT' WHEN 'mm' THEN 'MMT'
                    WHEN 'm2' THEN 'MTK' WHEN 'm3' THEN 'MTQ'
                    WHEN 'pcs' THEN 'H87' WHEN 'ea' THEN 'H87' WHEN 'piece' THEN 'H87' WHEN 'cai' THEN 'H87'
                    WHEN 'box' THEN 'BX' WHEN 'hop' THEN 'BX' WHEN 'carton' THEN 'CT' WHEN 'thung' THEN 'CT'
                    WHEN 'bag' THEN 'BG' WHEN 'bao' THEN 'BG' WHEN 'bottle' THEN 'BO' WHEN 'chai' THEN 'BO'
                    WHEN 'pack' THEN 'PK' WHEN 'goi' THEN 'PK'
                    WHEN 'h' THEN 'HUR' WHEN 'min' THEN 'MIN' WHEN 's' THEN 'SEC'
                END
                WHERE unece_code IS NULL
                  AND lower(code) IN ('kg','g','mg','t','tonne','l','ml','m','cm','mm','m2','m3','pcs','ea','piece','cai',
                                      'box','hop','carton','thung','bag','bao','bottle','chai','pack','goi','h','min','s');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantRls("manufacturing_document_sequences");
            migrationBuilder.DisableTenantRls("manufacturing_tenant_settings");
            migrationBuilder.DropTable(
                name: "manufacturing_document_sequences");

            migrationBuilder.DropTable(
                name: "manufacturing_tenant_settings");

            migrationBuilder.DropIndex(
                name: "IX_manufacturing_products_tenant_key_gtin",
                table: "manufacturing_products");

            migrationBuilder.DropColumn(
                name: "gln",
                table: "manufacturing_warehouses");

            migrationBuilder.DropColumn(
                name: "unece_code",
                table: "manufacturing_uoms");

            migrationBuilder.DropColumn(
                name: "gln",
                table: "manufacturing_suppliers");

            migrationBuilder.DropColumn(
                name: "gln",
                table: "manufacturing_storage_locations");

            migrationBuilder.DropColumn(
                name: "gtin",
                table: "manufacturing_products");

            migrationBuilder.DropColumn(
                name: "hs_code",
                table: "manufacturing_products");

            migrationBuilder.DropColumn(
                name: "gtin",
                table: "manufacturing_materials");

            migrationBuilder.DropColumn(
                name: "hs_code",
                table: "manufacturing_materials");

            migrationBuilder.DropColumn(
                name: "gln",
                table: "manufacturing_facilities");
        }
    }
}
