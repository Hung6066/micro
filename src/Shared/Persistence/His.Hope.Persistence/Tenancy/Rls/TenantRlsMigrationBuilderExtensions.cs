using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Migrations.Operations.Builders;

namespace His.Hope.Persistence.Tenancy.Rls;

/// <summary>
/// EF Core migration helpers that emit the ADR 019 policies, so policies are never written by
/// hand. All emitted SQL is idempotent.
/// </summary>
public static class TenantRlsMigrationBuilderExtensions
{
    /// <summary>
    /// Creates the <c>tenant_isolation</c> policy (and <c>tenant_cross_read</c> when the
    /// cross-tenant role exists) and, with <see cref="TenantRlsEnforcement.EnableAndForce"/>,
    /// enables and forces RLS. Pass the physical column name.
    /// </summary>
    public static OperationBuilder<SqlOperation> EnableTenantRls(
        this MigrationBuilder migrationBuilder,
        string table,
        string tenantColumn = TenantRlsSql.DefaultTenantColumn,
        string? schema = null,
        string? crossTenantRole = null,
        TenantRlsEnforcement enforcement = TenantRlsEnforcement.EnableAndForce) =>
        migrationBuilder.Sql(TenantRlsSql.EnableTenantRls(table, tenantColumn, schema, crossTenantRole, enforcement));

    /// <summary>Disables RLS on the table and drops both tenant policies.</summary>
    public static OperationBuilder<SqlOperation> DisableTenantRls(
        this MigrationBuilder migrationBuilder,
        string table,
        string? schema = null) =>
        migrationBuilder.Sql(TenantRlsSql.DisableTenantRls(table, schema));

    /// <summary>
    /// Runs a cross-tenant data migration statement with FORCE temporarily lifted on the given
    /// tables (the migration runs as the table owner; there is no BYPASSRLS role).
    /// </summary>
    public static OperationBuilder<SqlOperation> WithTenantRlsSuspended(
        this MigrationBuilder migrationBuilder,
        IReadOnlyCollection<string> tables,
        string sql,
        string? schema = null) =>
        migrationBuilder.Sql(TenantRlsSql.WithTenantRlsSuspended(tables, sql, schema));

    public static OperationBuilder<SqlOperation> WithTenantRlsSuspended(
        this MigrationBuilder migrationBuilder,
        string table,
        string sql,
        string? schema = null) =>
        migrationBuilder.WithTenantRlsSuspended([table], sql, schema);
}
