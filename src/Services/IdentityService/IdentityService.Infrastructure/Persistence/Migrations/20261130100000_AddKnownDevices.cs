using System;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Google-style unfamiliar-device sign-in: the per-user known device registry (only the
    /// SHA-256 of the device cookie token, a masked IP and an approximate location are kept)
    /// and the password_change_required flag set by "Không phải tôi". Production never runs
    /// the startup migrator; this ships as a hand-written migration.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261130100000_AddKnownDevices")]
    public partial class AddKnownDevices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "password_change_required",
                table: "asp_net_users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "known_devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    browser = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    os = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    device_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    first_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_ip_masked = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_location = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    trusted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    signed_out_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_known_devices", x => x.id);
                    table.ForeignKey(
                        name: "fk_known_devices_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_known_devices_user_id_device_token_hash",
                table: "known_devices",
                columns: new[] { "user_id", "device_token_hash" },
                unique: true);

            // A push registration made from a device-bound session is revoked with that device.
            migrationBuilder.AddColumn<Guid>(
                name: "known_device_id",
                table: "mobile_device_registrations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_mobile_device_registrations_known_device_id",
                table: "mobile_device_registrations",
                column: "known_device_id");

            // Push data map (e.g. {"type":"sign_in_prompt","promptId":"..."}) for the mobile app.
            migrationBuilder.AddColumn<string>(
                name: "data_json",
                table: "push_notification_outbox",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "data_json", table: "push_notification_outbox");
            migrationBuilder.DropIndex(name: "ix_mobile_device_registrations_known_device_id", table: "mobile_device_registrations");
            migrationBuilder.DropColumn(name: "known_device_id", table: "mobile_device_registrations");
            migrationBuilder.DropTable(name: "known_devices");
            migrationBuilder.DropColumn(name: "password_change_required", table: "asp_net_users");
        }
    }
}
