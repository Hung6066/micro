using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Data-only migration for the Manufacturing write permissions (every Manufacturing POST/PUT/PATCH now
    /// requires one, see ManufacturingWritePermissions). Production never runs the startup seeder, so the
    /// catalog rows and the role grants arrive here. Deploy IdentityService before ManufacturingService,
    /// otherwise operators get 403 on writes until this runs; users sign in again to get the new claims.
    /// Grants mirror IdentityDbInitializer: Admin gets all nine, the manufacturing role templates get
    /// the ones their job needs, and manufacturing.uom.manage (units shared by every tenant) stays Admin-only.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261203110000_SeedManufacturingWritePermissions")]
    public partial class SeedManufacturingWritePermissions : Migration
    {
        public const string CreatedBy = "migration:SeedManufacturingWritePermissions";

        /// <summary>(code, name, description)</summary>
        public static readonly (string Code, string Name, string Description)[] Permissions =
        [
            ("manufacturing.masterdata.manage", "Quản lý dữ liệu gốc sản xuất", "Sản phẩm, vật tư, nhà máy, kho và vị trí lưu trữ"),
            ("manufacturing.uom.manage", "Quản lý đơn vị tính dùng chung", "Đơn vị tính và quy đổi dùng chung cho mọi tenant, chỉ quản trị nền tảng"),
            ("manufacturing.inventory.manage", "Quản lý tồn kho", "Tạo lô, giữ hàng, nhả giữ hàng và phân bổ bán hàng"),
            ("manufacturing.procurement.manage", "Quản lý mua hàng", "Nhà cung cấp, RFQ, báo giá, đơn mua và nhận hàng"),
            ("manufacturing.procurement.approve", "Phê duyệt mua hàng", "Duyệt trạng thái đơn mua, nhà cung cấp và vật tư theo nhà cung cấp"),
            ("manufacturing.maintenance.manage", "Quản lý bảo trì", "Máy, kế hoạch bảo trì, lệnh công việc, dừng máy và hiệu chuẩn"),
            ("manufacturing.planning.manage", "Quản lý kế hoạch", "Dự báo, doanh số thực tế và dữ liệu kế hoạch"),
            ("manufacturing.recipe.manage", "Soạn công thức", "Tạo và nộp công thức sản xuất để phê duyệt"),
            ("manufacturing.production.plan", "Lập lệnh sản xuất", "Tạo, phát hành và hủy lệnh sản xuất"),
        ];

        /// <summary>role name to granted permission codes.</summary>
        public static readonly (string Role, string[] Codes)[] Grants =
        [
            ("Admin", Permissions.Select(p => p.Code).ToArray()),
            ("ManufacturingPlantManager",
            [
                "manufacturing.masterdata.manage", "manufacturing.inventory.manage", "manufacturing.procurement.manage",
                "manufacturing.procurement.approve", "manufacturing.maintenance.manage", "manufacturing.planning.manage",
                "manufacturing.recipe.manage", "manufacturing.production.plan",
            ]),
            ("ManufacturingProductionPlanner",
            [
                "manufacturing.inventory.manage", "manufacturing.planning.manage", "manufacturing.recipe.manage",
                "manufacturing.production.plan",
            ]),
            ("ManufacturingRecipeManager", ["manufacturing.recipe.manage"]),
            ("ManufacturingMaintenanceTechnician", ["manufacturing.maintenance.manage"]),
        ];

        /// <summary>Upgrade SQL, idempotent (also used by the test).</summary>
        public static string UpSql()
        {
            var values = string.Join(",\n", Permissions.Select(p =>
                $"    ('{p.Code}', '{p.Name}', 'Manufacturing', '{p.Description}', TRUE, FALSE, now())"));
            var grants = string.Join("\n", Grants.SelectMany(g => g.Codes.Select(code => $"""
                INSERT INTO role_permissions (role_id, permission_code, created_at, created_by, is_deleted)
                SELECT r.id, '{code}', now(), '{CreatedBy}', FALSE
                  FROM asp_net_roles r
                 WHERE r.name = '{g.Role}'
                ON CONFLICT (role_id, permission_code) DO UPDATE SET is_deleted = FALSE, deleted_at = NULL, deleted_by = NULL;
                """)));
            return $"""
                INSERT INTO iam_permissions (code, name, "group", description, is_system, is_deleted, created_at)
                VALUES
                {values}
                ON CONFLICT (code) DO NOTHING;
                {grants}
                """;
        }

        /// <summary>Downgrade SQL: removes only what this migration added.</summary>
        public static string DownSql()
        {
            var codes = string.Join(", ", Permissions.Select(p => $"'{p.Code}'"));
            return $"""
                DELETE FROM role_permissions WHERE permission_code IN ({codes});
                DELETE FROM iam_permissions WHERE code IN ({codes}) AND is_system;
                """;
        }

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql());

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql());
    }
}
