using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// Event receipts are a tenant-global table (no RLS), so the receipts endpoint filters on
    /// tenant_key. Existing rows are backfilled from the tenant named in the stored payload
    /// (camelCase from the analytics consumer, PascalCase from the commerce order allocation).
    /// Rows whose content is not valid JSON or names no tenant stay NULL and are never shown to
    /// a tenant.
    /// </summary>
    public partial class AddTenantKeyToEventReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "tenant_key",
                table: "manufacturing_event_receipts",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_event_receipts_tenant_key_received_at",
                table: "manufacturing_event_receipts",
                columns: new[] { "tenant_key", "received_at" });

            // Row by row so one malformed payload cannot fail the migration: the jsonb cast
            // runs in its own exception block and an invalid row is simply left unattributed.
            migrationBuilder.Sql(
                """
                DO $$
                DECLARE
                    receipt record;
                    payload jsonb;
                    tenant text;
                BEGIN
                    FOR receipt IN
                        SELECT id, content
                        FROM manufacturing_event_receipts
                        WHERE tenant_key IS NULL AND left(ltrim(content), 1) = '{'
                    LOOP
                        BEGIN
                            payload := receipt.content::jsonb;
                        EXCEPTION WHEN others THEN
                            payload := NULL;
                        END;

                        IF payload IS NOT NULL AND jsonb_typeof(payload) = 'object' THEN
                            tenant := NULLIF(btrim(COALESCE(payload ->> 'tenantKey', payload ->> 'TenantKey')), '');
                            IF tenant IS NOT NULL AND length(tenant) <= 100 THEN
                                UPDATE manufacturing_event_receipts SET tenant_key = tenant WHERE id = receipt.id;
                            END IF;
                        END IF;
                    END LOOP;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_manufacturing_event_receipts_tenant_key_received_at",
                table: "manufacturing_event_receipts");

            migrationBuilder.DropColumn(
                name: "tenant_key",
                table: "manufacturing_event_receipts");
        }
    }
}
