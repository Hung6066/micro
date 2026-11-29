using System;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Zero Trust 2.3 and 3.6: the operator device inventory with signed posture reports
    /// (latest report on the device, bounded history in its own table), the quarterly access
    /// review sign-offs, and the break-glass-only permission that exempts an incident
    /// responder from the device posture gate. Production never runs the startup seeder.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261129100000_AddOperatorDevicePosture")]
    public partial class AddOperatorDevicePosture : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "operator_devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    platform = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    public_key = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    enrolled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    enrolled_by = table.Column<Guid>(type: "uuid", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    disabled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    disabled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    last_report_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_report_timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    os_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_patch_date = table.Column<DateOnly>(type: "date", nullable: true),
                    disk_encryption = table.Column<bool>(type: "boolean", nullable: true),
                    screen_lock = table.Column<bool>(type: "boolean", nullable: true),
                    firewall = table.Column<bool>(type: "boolean", nullable: true),
                    posture_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    posture_reasons = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table => table.PrimaryKey("pk_operator_devices", x => x.id));

            migrationBuilder.CreateTable(
                name: "operator_device_posture_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    report_timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    os_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    last_patch_date = table.Column<DateOnly>(type: "date", nullable: false),
                    disk_encryption = table.Column<bool>(type: "boolean", nullable: false),
                    screen_lock = table.Column<bool>(type: "boolean", nullable: false),
                    firewall = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reasons = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table => table.PrimaryKey("pk_operator_device_posture_reports", x => x.id));

            migrationBuilder.CreateTable(
                name: "access_review_sign_offs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    quarter = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    signed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    signed_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    signed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table => table.PrimaryKey("pk_access_review_sign_offs", x => x.id));

            migrationBuilder.CreateIndex(
                name: "ix_operator_devices_fingerprint",
                table: "operator_devices",
                column: "fingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_operator_devices_owner_user_id_name",
                table: "operator_devices",
                columns: new[] { "owner_user_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_operator_device_posture_reports_device_id_received_at",
                table: "operator_device_posture_reports",
                columns: new[] { "device_id", "received_at" });

            migrationBuilder.CreateIndex(
                name: "ix_access_review_sign_offs_quarter_signed_by",
                table: "access_review_sign_offs",
                columns: new[] { "quarter", "signed_by" },
                unique: true);

            // Break-glass-only exemption from the device posture gate (catalog row; never a role grant).
            migrationBuilder.Sql("""
                INSERT INTO iam_permissions (code, name, "group", description, is_system, is_deleted, created_at)
                VALUES
                    ('zerotrust.device.exempt',
                     'Miễn kiểm tra thiết bị',
                     'Zero Trust',
                     'Tạm miễn yêu cầu thiết bị đạt chuẩn khi truy cập console OpenShip, chỉ cấp qua break-glass',
                     TRUE, FALSE, now())
                ON CONFLICT (code) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM iam_permissions WHERE code = 'zerotrust.device.exempt' AND is_system;");
            migrationBuilder.DropTable(name: "access_review_sign_offs");
            migrationBuilder.DropTable(name: "operator_device_posture_reports");
            migrationBuilder.DropTable(name: "operator_devices");
        }
    }
}
