using System;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Time-bound access requests. <c>expires_at</c> stays the pending deadline (unchanged create
    /// contract); <c>access_duration_hours</c> keeps the requested access duration (ExpiryHours,
    /// 1 to 72), <c>granted_role_ids_json</c> the roles an approval actually added,
    /// <c>access_expires_at</c> the end of the access window and <c>access_revoked_at</c> when the
    /// granted roles were removed. Requests approved before this migration keep null
    /// granted roles and access expiry: they are legacy approvals and are never auto-revoked.
    /// Pending requests get their duration back-filled from the pending window they were created
    /// with (expires_at - requested_at). Production never runs migrations at startup.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261202090000_AddAccessRequestGrantLifecycle")]
    public partial class AddAccessRequestGrantLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "access_duration_hours",
                table: "access_requests",
                type: "integer",
                nullable: false,
                defaultValue: 24);

            migrationBuilder.AddColumn<string>(
                name: "granted_role_ids_json",
                table: "access_requests",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "access_expires_at",
                table: "access_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "access_revoked_at",
                table: "access_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE access_requests
                SET access_duration_hours = GREATEST(1, LEAST(72,
                    ROUND(EXTRACT(EPOCH FROM (expires_at - requested_at)) / 3600.0)::integer));
                """);

            migrationBuilder.CreateIndex(
                name: "ix_access_requests_access_expires_at",
                table: "access_requests",
                column: "access_expires_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_access_requests_access_expires_at",
                table: "access_requests");

            migrationBuilder.DropColumn(name: "access_revoked_at", table: "access_requests");
            migrationBuilder.DropColumn(name: "access_expires_at", table: "access_requests");
            migrationBuilder.DropColumn(name: "granted_role_ids_json", table: "access_requests");
            migrationBuilder.DropColumn(name: "access_duration_hours", table: "access_requests");
        }
    }
}
