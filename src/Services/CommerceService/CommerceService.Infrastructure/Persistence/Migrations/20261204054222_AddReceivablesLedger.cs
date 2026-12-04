using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReceivablesLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "commerce_receivable_entries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RecordedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_receivable_entries", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_receivable_entries_TenantKey_OrganizationId_Occurr~",
                table: "commerce_receivable_entries",
                columns: new[] { "TenantKey", "OrganizationId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_receivable_entries_TenantKey_Source_Kind_Reference",
                table: "commerce_receivable_entries",
                columns: new[] { "TenantKey", "Source", "Kind", "Reference" },
                unique: true,
                filter: "\"Reference\" <> ''");

            migrationBuilder.EnableTenantRls("commerce_receivable_entries", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
            // The ledger is append-only: corrections are new adjustment lines.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION commerce_receivable_entries_append_only() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'commerce_receivable_entries is append-only (% refused)', TG_OP
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;
                CREATE TRIGGER commerce_receivable_entries_no_update_delete
                    BEFORE UPDATE OR DELETE ON commerce_receivable_entries
                    FOR EACH ROW EXECUTE FUNCTION commerce_receivable_entries_append_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS commerce_receivable_entries_no_update_delete ON commerce_receivable_entries;
                DROP FUNCTION IF EXISTS commerce_receivable_entries_append_only();
                """);
            migrationBuilder.DisableTenantRls("commerce_receivable_entries");

            migrationBuilder.DropTable(
                name: "commerce_receivable_entries");
        }
    }
}
