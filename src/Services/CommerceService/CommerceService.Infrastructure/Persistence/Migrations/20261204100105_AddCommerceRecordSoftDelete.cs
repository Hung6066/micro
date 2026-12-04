using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Plan 2.8: soft-delete columns (IsDeleted default false, DeletedAt, DeletedBy) on orders, order lines,
    /// RFQs, RFQ lines, buyer companies and buyer addresses. Additive; existing rows stay visible.
    /// CommerceRetentionPurge removes only rows soft-deleted longer ago than the retention period.
    /// The receivables ledger and the audit trail are untouched: their append-only triggers stay as they are.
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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
