using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Data only (no model change): OpenIddict 6 renamed two stored endpoint permissions,
    /// <c>ept:logout</c> to <c>ept:end_session</c> and <c>ept:device</c> to
    /// <c>ept:device_authorization</c>. OpenIddict 6.x still accepts the old values, so this is a
    /// clean-up that keeps stored clients on the names the code now writes. Only the exact quoted
    /// JSON strings are replaced; a client that already holds the new value just loses the old one
    /// (no duplicates). No other stored OpenIddict value (token types, statuses, other permission
    /// prefixes) changed between 5.7 and 6.4. Down restores the 5.x names, which 5.x requires.
    /// Production never runs migrations at startup.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261202110000_RenameOpenIddictEndpointPermissions")]
    public partial class RenameOpenIddictEndpointPermissions : Migration
    {
        /// <summary>Upgrade SQL (also run by the integration test against seeded clients).</summary>
        public static readonly string UpSql =
            Rename("ept:logout", "ept:end_session") + Rename("ept:device", "ept:device_authorization");

        /// <summary>Downgrade SQL: back to the OpenIddict 5.x permission names.</summary>
        public static readonly string DownSql =
            Rename("ept:end_session", "ept:logout") + Rename("ept:device_authorization", "ept:device");

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);

        // permissions is a JSON array stored as text. Clients holding only the old value get it
        // replaced in place (order and formatting kept); clients holding both drop the old one.
        // The concurrency token changes so a stale admin edit cannot write the old value back.
        private static string Rename(string from, string to) => $"""
            UPDATE openiddict_applications
               SET permissions = replace(permissions, '"{from}"', '"{to}"'),
                   concurrency_token = gen_random_uuid()::text
             WHERE permissions LIKE '%"{from}"%'
               AND permissions NOT LIKE '%"{to}"%';
            UPDATE openiddict_applications
               SET permissions = (permissions::jsonb - '{from}')::text,
                   concurrency_token = gen_random_uuid()::text
             WHERE permissions LIKE '%"{from}"%';

            """;
    }
}
