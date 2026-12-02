using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Tenant-scoped Database Access grants (micro ADR 019 section 7, openship db-access-design.md section 20).
    /// <c>db_access_databases.tenant_rls</c> flags a database that isolates tenants with RLS on
    /// <c>app.tenant_key</c> (default false: every existing database keeps today's behaviour).
    /// <c>db_access_grants.tenant_key</c> is the tenant a grant is limited to (null = none) and
    /// <c>cross_tenant</c> records that a grant on a tenant-RLS database was requested without one
    /// (break-glass). <c>db_access_audit_records.tenant_key</c> is the tenant the gateway set for the
    /// statement. All columns are nullable or defaulted, so no existing row is rewritten beyond the
    /// defaults. Production never runs migrations at startup.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261202120000_AddDbAccessTenantScopedGrants")]
    public partial class AddDbAccessTenantScopedGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "tenant_rls",
                table: "db_access_databases",
                type: "boolean",
                nullable: true,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "tenant_key",
                table: "db_access_grants",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "cross_tenant",
                table: "db_access_grants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "tenant_key",
                table: "db_access_audit_records",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "tenant_key",
                table: "db_access_audit_records");

            migrationBuilder.DropColumn(
                name: "cross_tenant",
                table: "db_access_grants");

            migrationBuilder.DropColumn(
                name: "tenant_key",
                table: "db_access_grants");

            migrationBuilder.DropColumn(
                name: "tenant_rls",
                table: "db_access_databases");
        }
    }
}
