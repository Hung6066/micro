using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Commerce audit trail: an append-only, per-tenant hash-chained record of price, order status,
    /// RFQ quote and buyer profile changes; plus who answered an RFQ.
    /// </summary>
    /// <remarks>
    /// The table is tenant-scoped (RLS policies only, as in AddTenantRlsPolicies; enforcement follows
    /// TenantRls:Enforce) and refuses UPDATE and DELETE in the database, so not even the service's own
    /// role can rewrite history through EF or SQL.
    /// </remarks>
    public partial class AddCommerceAuditTrail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RespondedBy",
                table: "commerce_rfqs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "commerce_audit_events",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    EntityType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    EntityId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Action = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Changes = table.Column<string>(type: "text", nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ChainSequence = table.Column<long>(type: "bigint", nullable: false),
                    PreviousHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_audit_events", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_audit_events_TenantKey_ChainSequence",
                table: "commerce_audit_events",
                columns: new[] { "TenantKey", "ChainSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_commerce_audit_events_TenantKey_EntityType_EntityId",
                table: "commerce_audit_events",
                columns: new[] { "TenantKey", "EntityType", "EntityId" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_audit_events_TenantKey_OccurredAt",
                table: "commerce_audit_events",
                columns: new[] { "TenantKey", "OccurredAt" });

            migrationBuilder.EnableTenantRls(
                "commerce_audit_events",
                tenantColumn: "TenantKey",
                enforcement: TenantRlsEnforcement.PoliciesOnly);

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION commerce_audit_events_append_only() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'commerce_audit_events is append-only (% refused)', TG_OP
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;
                CREATE TRIGGER commerce_audit_events_no_update_delete
                    BEFORE UPDATE OR DELETE ON commerce_audit_events
                    FOR EACH ROW EXECUTE FUNCTION commerce_audit_events_append_only();
                CREATE TRIGGER commerce_audit_events_no_truncate
                    BEFORE TRUNCATE ON commerce_audit_events
                    FOR EACH STATEMENT EXECUTE FUNCTION commerce_audit_events_append_only();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS commerce_audit_events_no_truncate ON commerce_audit_events;
                DROP TRIGGER IF EXISTS commerce_audit_events_no_update_delete ON commerce_audit_events;
                DROP FUNCTION IF EXISTS commerce_audit_events_append_only();
                """);
            migrationBuilder.DisableTenantRls("commerce_audit_events");

            migrationBuilder.DropTable(
                name: "commerce_audit_events");

            migrationBuilder.DropColumn(
                name: "RespondedBy",
                table: "commerce_rfqs");
        }
    }
}
