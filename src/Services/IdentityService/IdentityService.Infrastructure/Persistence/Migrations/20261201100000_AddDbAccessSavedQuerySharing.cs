using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDbAccessSavedQuerySharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "shared",
                table: "db_access_saved_queries",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "shared_at",
                table: "db_access_saved_queries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_db_access_saved_queries_db_shared",
                table: "db_access_saved_queries",
                columns: new[] { "db", "shared" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_db_access_saved_queries_db_shared",
                table: "db_access_saved_queries");

            migrationBuilder.DropColumn(
                name: "shared",
                table: "db_access_saved_queries");

            migrationBuilder.DropColumn(
                name: "shared_at",
                table: "db_access_saved_queries");
        }
    }
}
