using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// Plan 2.2: per-change old/new values (<c>changes</c>, text so the hashed bytes survive) and a
    /// per-tenant SHA-256 chain (<c>chain_sequence</c>, <c>previous_hash</c>, <c>hash</c>). All new
    /// columns are nullable: existing rows predate the chain and are left as they are. The unique
    /// (tenant_key, chain_sequence) index backs the advisory lock, so two writers can never fork a chain.
    /// </summary>
    public partial class AddAuditTrailHashChain : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "chain_sequence",
                table: "manufacturing_audit_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "changes",
                table: "manufacturing_audit_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "hash",
                table: "manufacturing_audit_events",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "previous_hash",
                table: "manufacturing_audit_events",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_audit_events_tenant_occurred_at",
                table: "manufacturing_audit_events",
                columns: new[] { "tenant_key", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ux_manufacturing_audit_events_tenant_chain_sequence",
                table: "manufacturing_audit_events",
                columns: new[] { "tenant_key", "chain_sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_manufacturing_audit_events_tenant_occurred_at",
                table: "manufacturing_audit_events");

            migrationBuilder.DropIndex(
                name: "ux_manufacturing_audit_events_tenant_chain_sequence",
                table: "manufacturing_audit_events");

            migrationBuilder.DropColumn(
                name: "chain_sequence",
                table: "manufacturing_audit_events");

            migrationBuilder.DropColumn(
                name: "changes",
                table: "manufacturing_audit_events");

            migrationBuilder.DropColumn(
                name: "hash",
                table: "manufacturing_audit_events");

            migrationBuilder.DropColumn(
                name: "previous_hash",
                table: "manufacturing_audit_events");
        }
    }
}
