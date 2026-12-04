using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRfqQuoteValidityAndBuyerDecision : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BuyerDecidedAt",
                table: "commerce_rfqs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BuyerDecidedBy",
                table: "commerce_rfqs",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ValidUntil",
                table: "commerce_rfqs",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BuyerDecidedAt",
                table: "commerce_rfqs");

            migrationBuilder.DropColumn(
                name: "BuyerDecidedBy",
                table: "commerce_rfqs");

            migrationBuilder.DropColumn(
                name: "ValidUntil",
                table: "commerce_rfqs");
        }
    }
}
