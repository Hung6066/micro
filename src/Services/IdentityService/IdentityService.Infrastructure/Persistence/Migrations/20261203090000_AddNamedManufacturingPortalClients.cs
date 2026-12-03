using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Data only (no model change): the two manufacturing SPAs move from clients OpenShip provisions
    /// per deployment (<c>os-…</c>, whose id changes on every rotation) to named public clients
    /// managed here, so per-client policy (PAR, max auth age, audit) keeps a stable client id:
    /// <list type="bullet">
    /// <item><c>manufacturing-app</c>: internal-operator-app at https://operator.nacoms.com.vn.</item>
    /// <item><c>manufacturing-buyer-app</c>: manufacturing-buyer-app at https://web.nacoms.com.vn.</item>
    /// </list>
    /// Permissions match the OpenShip clients they replace (same scopes, PKCE required) plus the
    /// end-session endpoint and the <c>/auth/login</c> post-logout URI the apps already send.
    /// A client that already exists (created by the development seeder or by an administrator) is
    /// left untouched. Production never runs migrations at startup.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261203090000_AddNamedManufacturingPortalClients")]
    public partial class AddNamedManufacturingPortalClients : Migration
    {
        private const string CommonPermissions =
            "\"ept:authorization\",\"ept:token\",\"ept:end_session\",\"ept:revocation\"," +
            "\"gt:authorization_code\",\"gt:refresh_token\",\"rst:code\"," +
            "\"scp:openid\",\"scp:profile\",\"scp:email\",\"scp:roles\",\"scp:offline_access\",\"scp:hishop:permissions\"";

        /// <summary>Upgrade SQL (also run by the integration test).</summary>
        public static readonly string UpSql =
            Insert(
                "manufacturing-app",
                "Nacoms Manufacturing Operator",
                $"[{CommonPermissions},\"scp:hishop:admin\"]",
                "https://operator.nacoms.com.vn") +
            Insert(
                "manufacturing-buyer-app",
                "Nacoms Manufacturing Buyer",
                $"[{CommonPermissions}]",
                "https://web.nacoms.com.vn");

        /// <summary>Downgrade SQL: removes only the rows this migration created.</summary>
        public static readonly string DownSql = """
            DELETE FROM openiddict_applications
             WHERE client_id IN ('manufacturing-app', 'manufacturing-buyer-app')
               AND created_by = 'migration:AddNamedManufacturingPortalClients';

            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);

        private static string Insert(string clientId, string displayName, string permissions, string origin) => $"""
            INSERT INTO openiddict_applications (id, application_type, client_id, client_secret, client_type, concurrency_token,
                consent_type, display_name, permissions, redirect_uris, post_logout_redirect_uris, requirements, settings,
                is_deleted, created_at, created_by)
            SELECT gen_random_uuid()::text, NULL, '{clientId}', NULL, 'public', gen_random_uuid()::text,
                   NULL, '{displayName}', '{permissions}',
                   '["{origin}/auth/callback"]', '["{origin}/auth/login"]', '["ft:pkce"]', '{"{}"}',
                   FALSE, now(), 'migration:AddNamedManufacturingPortalClients'
            WHERE NOT EXISTS (SELECT 1 FROM openiddict_applications WHERE client_id = '{clientId}');

            """;
    }
}
