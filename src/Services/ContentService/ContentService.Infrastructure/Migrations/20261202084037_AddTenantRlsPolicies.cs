using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.ContentService.Infrastructure.Migrations
{
    /// <summary>
    /// ADR 019 P1: tenant_isolation (and, where the <c>&lt;db&gt;_cross_tenant</c> role exists,
    /// read-only tenant_cross_read) policies on every tenant-scoped Content table. Content has no
    /// child tables, so no tenant_key backfill is needed.
    /// </summary>
    /// <remarks>
    /// Policies only (<see cref="TenantRlsEnforcement.PoliciesOnly"/>): this migration does NOT
    /// enable row-level security, so it cannot lock out a deployment that still runs with
    /// <c>TenantRls:Enabled=false</c>. ENABLE + FORCE (or NO FORCE + DISABLE) is applied after
    /// migrations by <c>MigrateContentDatabaseAsync</c> through <see cref="TenantRlsStateApplier"/>
    /// according to <c>TenantRls:Enforce</c>. The list is literal on purpose: a migration must not
    /// change when the model changes later.
    /// </remarks>
    public partial class AddTenantRlsPolicies : Migration
    {
        internal static readonly string[] TenantScopedTables =
        [
            "content_articles",
            "content_banners",
            "content_media_assets",
            "content_newsletter_subscriptions",
            "content_partnership_inquiries",
            "content_story_blocks",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantScopedTables)
            {
                migrationBuilder.EnableTenantRls(
                    table,
                    tenantColumn: "tenant_key",
                    enforcement: TenantRlsEnforcement.PoliciesOnly);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantScopedTables)
                migrationBuilder.DisableTenantRls(table);
        }
    }
}
