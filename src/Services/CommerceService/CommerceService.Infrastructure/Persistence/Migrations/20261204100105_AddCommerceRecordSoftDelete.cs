using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Plan 2.8: soft-delete columns (IsDeleted default false, DeletedAt, DeletedBy) on orders, order lines,
    /// RFQs, RFQ lines, buyer companies and buyer addresses. Additive; existing rows stay visible.
    /// CommerceRetentionPurge removes only rows soft-deleted longer ago than the retention period.
    /// The receivables ledger stays append-only, with one narrow exception for that purge: a DELETE is let
    /// through only inside a transaction that set <c>commerce.retention_purge = on</c> (set_config, local) and
    /// only for a row whose OccurredAt is more than 10 years old (the accounting-law minimum), so the database
    /// itself refuses to remove younger ledger rows. UPDATE is still always refused. The audit trail trigger is
    /// unchanged (never deleted).
    /// </summary>
    public partial class AddCommerceRecordSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "commerce_rfqs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "commerce_rfqs",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "commerce_rfqs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "commerce_rfq_lines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "commerce_rfq_lines",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "commerce_rfq_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "commerce_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "commerce_orders",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "commerce_orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "commerce_order_lines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "commerce_order_lines",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "commerce_order_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "commerce_buyer_organizations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "commerce_buyer_organizations",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "commerce_buyer_organizations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeletedAt",
                table: "commerce_buyer_addresses",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "commerce_buyer_addresses",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "commerce_buyer_addresses",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION commerce_receivable_entries_append_only() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE'
                       AND current_setting('commerce.retention_purge', true) = 'on'
                       AND OLD."OccurredAt" < now() - interval '10 years' THEN
                        RETURN OLD;
                    END IF;
                    RAISE EXCEPTION 'commerce_receivable_entries is append-only (% refused)', TG_OP
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION commerce_receivable_entries_append_only() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'commerce_receivable_entries is append-only (% refused)', TG_OP
                        USING ERRCODE = 'insufficient_privilege';
                END;
                $$;
                """);

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "commerce_rfqs");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "commerce_rfqs");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "commerce_rfqs");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "commerce_rfq_lines");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "commerce_rfq_lines");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "commerce_rfq_lines");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "commerce_orders");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "commerce_order_lines");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "commerce_order_lines");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "commerce_order_lines");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "commerce_buyer_organizations");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "commerce_buyer_organizations");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "commerce_buyer_organizations");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "commerce_buyer_addresses");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "commerce_buyer_addresses");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "commerce_buyer_addresses");
        }
    }
}
