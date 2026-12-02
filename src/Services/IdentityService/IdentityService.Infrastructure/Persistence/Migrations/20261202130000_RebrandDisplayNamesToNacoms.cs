using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Data only (no model change): the product is branded Nacoms / Nacoms Group. Seeded client and
    /// scope display names (shown on the consent page and in the admin app) and the root IAM
    /// organization still read "His.Hope". Only display text changes; client ids, scope names,
    /// keys and the JWT audience are untouched. Rows renamed by an administrator are left alone
    /// because only names that still start with "His.Hope" are rewritten.
    /// Production never runs migrations at startup.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261202130000_RebrandDisplayNamesToNacoms")]
    public partial class RebrandDisplayNamesToNacoms : Migration
    {
        /// <summary>Upgrade SQL.</summary>
        public static readonly string UpSql = """
            UPDATE openiddict_applications
               SET display_name = 'Nacoms' || substr(display_name, length('His.Hope') + 1),
                   concurrency_token = gen_random_uuid()::text
             WHERE display_name LIKE 'His.Hope%';
            UPDATE openiddict_scopes
               SET display_name = 'Nacoms' || substr(display_name, length('His.Hope') + 1),
                   concurrency_token = gen_random_uuid()::text
             WHERE display_name LIKE 'His.Hope%';
            UPDATE iam_scopes
               SET display_name = 'Nacoms Group'
             WHERE kind = 'organization' AND key = 'his-hope' AND display_name = 'His.Hope Healthcare';

            """;

        /// <summary>Downgrade SQL.</summary>
        public static readonly string DownSql = """
            UPDATE openiddict_applications
               SET display_name = 'His.Hope' || substr(display_name, length('Nacoms') + 1),
                   concurrency_token = gen_random_uuid()::text
             WHERE display_name LIKE 'Nacoms%';
            UPDATE openiddict_scopes
               SET display_name = 'His.Hope' || substr(display_name, length('Nacoms') + 1),
                   concurrency_token = gen_random_uuid()::text
             WHERE display_name LIKE 'Nacoms%';
            UPDATE iam_scopes
               SET display_name = 'His.Hope Healthcare'
             WHERE kind = 'organization' AND key = 'his-hope' AND display_name = 'Nacoms Group';

            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(UpSql);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(DownSql);
    }
}
