using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Data-only migration: buyer-company management, credit review and receivables recording get their own
    /// permissions (docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md). They used to ride on
    /// commerce.orders.update, so every role holding that today receives all three: nobody loses access, and
    /// an administrator can narrow them afterwards.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261204120000_SeedCommerceCustomerAndCreditPermissions")]
    public partial class SeedCommerceCustomerAndCreditPermissions : Migration
    {
        public static readonly (string Code, string Name, string Description)[] Permissions =
        [
            ("commerce.customers.manage", "Quản lý công ty khách hàng", "Tạo/sửa công ty buyer, thành viên, lời mời, hạng giá, điều khoản thanh toán"),
            ("commerce.credit.approve", "Duyệt tín dụng", "Cho đi tiếp hoặc từ chối đơn vượt hạn mức tín dụng"),
            ("commerce.receivables.record", "Ghi nhận công nợ", "Ghi thanh toán, giảm trừ, điều chỉnh công nợ khách hàng"),
        ];

        public const string SourcePermission = "commerce.orders.update";

        public static string UpSql() => string.Join("\n", Permissions.Select(p => $"""
            INSERT INTO iam_permissions (code, name, "group", description, is_system, is_deleted, created_at)
            VALUES ('{p.Code}', '{p.Name}', 'Commerce', '{p.Description}', TRUE, FALSE, now())
            ON CONFLICT (code) DO NOTHING;
            INSERT INTO role_permissions (role_id, permission_code, created_at, created_by, is_deleted)
            SELECT rp.role_id, '{p.Code}', now(), 'migration:SeedCommerceCustomerAndCreditPermissions', FALSE
              FROM role_permissions rp
             WHERE rp.permission_code = '{SourcePermission}' AND NOT rp.is_deleted
            ON CONFLICT (role_id, permission_code) DO UPDATE SET is_deleted = FALSE, deleted_at = NULL, deleted_by = NULL;
            """));

        public static string DownSql() => string.Join("\n", Permissions.Select(p => $"""
            DELETE FROM role_permissions WHERE permission_code = '{p.Code}';
            DELETE FROM iam_permissions WHERE code = '{p.Code}' AND is_system;
            """));

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql());

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql());
    }
}
