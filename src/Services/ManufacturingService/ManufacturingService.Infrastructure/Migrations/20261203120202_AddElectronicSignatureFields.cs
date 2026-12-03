using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingService.Infrastructure.Migrations
{
    /// <summary>
    /// Plan 2.1: electronic signatures of GMP decisions (21 CFR Part 11 §11.50 / §11.200) are stored
    /// in manufacturing_business_signatures with the meaning, the signer's subject, the session's
    /// auth_time and amr, and a SHA-256 of the signed record. All columns are nullable: rows written
    /// through POST /business-signatures leave them empty. The one-signature-per-actor-and-action
    /// unique index now applies to those manual signatures only, because a decision route can be signed
    /// again by the same person (a lot released, held and released again).
    /// </summary>
    public partial class AddElectronicSignatureFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_manufacturing_business_signatures_tenant_key_entity_type_en~",
                table: "manufacturing_business_signatures");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "authenticated_at",
                table: "manufacturing_business_signatures",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "authentication_methods",
                table: "manufacturing_business_signatures",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "meaning",
                table: "manufacturing_business_signatures",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "record_hash",
                table: "manufacturing_business_signatures",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "signer_subject",
                table: "manufacturing_business_signatures",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_business_signatures_tenant_key_entity_type_en~",
                table: "manufacturing_business_signatures",
                columns: new[] { "tenant_key", "entity_type", "entity_id", "action", "actor" },
                unique: true,
                filter: "meaning IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_manufacturing_business_signatures_entity",
                table: "manufacturing_business_signatures",
                columns: new[] { "tenant_key", "entity_type", "entity_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_manufacturing_business_signatures_entity",
                table: "manufacturing_business_signatures");

            migrationBuilder.DropIndex(
                name: "IX_manufacturing_business_signatures_tenant_key_entity_type_en~",
                table: "manufacturing_business_signatures");

            // Electronic signatures can repeat per actor and action; the unfiltered index cannot be
            // restored while they exist, so they are removed together with their columns.
            migrationBuilder.Sql("DELETE FROM manufacturing_business_signatures WHERE meaning IS NOT NULL;");

            migrationBuilder.DropColumn(
                name: "authenticated_at",
                table: "manufacturing_business_signatures");

            migrationBuilder.DropColumn(
                name: "authentication_methods",
                table: "manufacturing_business_signatures");

            migrationBuilder.DropColumn(
                name: "meaning",
                table: "manufacturing_business_signatures");

            migrationBuilder.DropColumn(
                name: "record_hash",
                table: "manufacturing_business_signatures");

            migrationBuilder.DropColumn(
                name: "signer_subject",
                table: "manufacturing_business_signatures");

            migrationBuilder.CreateIndex(
                name: "IX_manufacturing_business_signatures_tenant_key_entity_type_en~",
                table: "manufacturing_business_signatures",
                columns: new[] { "tenant_key", "entity_type", "entity_id", "action", "actor" },
                unique: true);
        }
    }
}
