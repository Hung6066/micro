using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// Plan 2.1: electronic signatures are stored in two phases (Pending before the decision runs, then
    /// Signed or Abandoned), so a decision and its signature never diverge. Additive only: status defaults
    /// to 'Signed', which is what every existing row is (they were written after the decision succeeded),
    /// and finalized_at is backfilled from signed_at. created_at already exists (shared lifecycle column);
    /// the partial index serves the reconciliation sweep over stale Pending rows.
    /// </summary>
    public partial class AddElectronicSignatureTwoPhaseStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "finalized_at",
                table: "manufacturing_business_signatures",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "manufacturing_business_signatures",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Signed");

            migrationBuilder.Sql(
                "UPDATE manufacturing_business_signatures SET finalized_at = signed_at WHERE finalized_at IS NULL;");

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_business_signatures_pending",
                table: "manufacturing_business_signatures",
                columns: new[] { "tenant_key", "created_at" },
                filter: "status = 'Pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_manufacturing_business_signatures_pending",
                table: "manufacturing_business_signatures");

            migrationBuilder.DropColumn(
                name: "finalized_at",
                table: "manufacturing_business_signatures");

            migrationBuilder.DropColumn(
                name: "status",
                table: "manufacturing_business_signatures");
        }
    }
}
