using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Data-only migration: manufacturing.audit.read lets a user read the Manufacturing audit trail
    /// (old/new values, hash chain verification). Granted to Admin, the plant manager and the quality
    /// manager, who review records for ISO 22000 / FSSC 22000 audits.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261203120000_SeedManufacturingAuditReadPermission")]
    public partial class SeedManufacturingAuditReadPermission : Migration
    {
        public const string Code = "manufacturing.audit.read";
        public static readonly string[] Roles = ["Admin", "ManufacturingPlantManager", "ManufacturingQualityManager"];

        public static string UpSql() => $"""
            INSERT INTO iam_permissions (code, name, "group", description, is_system, is_deleted, created_at)
            VALUES ('{Code}', 'Xem nhật ký sản xuất', 'Manufacturing', 'Xem nhật ký thay đổi (giá trị trước/sau) và kiểm tra chuỗi hash của dữ liệu sản xuất', TRUE, FALSE, now())
            ON CONFLICT (code) DO NOTHING;
            INSERT INTO role_permissions (role_id, permission_code, created_at, created_by, is_deleted)
            SELECT r.id, '{Code}', now(), 'migration:SeedManufacturingAuditReadPermission', FALSE
              FROM asp_net_roles r
             WHERE r.name IN ({string.Join(", ", Roles.Select(role => $"'{role}'"))})
            ON CONFLICT (role_id, permission_code) DO UPDATE SET is_deleted = FALSE, deleted_at = NULL, deleted_by = NULL;
            """;

        public static string DownSql() => $"""
            DELETE FROM role_permissions WHERE permission_code = '{Code}';
            DELETE FROM iam_permissions WHERE code = '{Code}' AND is_system;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql());

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql());
    }
}
