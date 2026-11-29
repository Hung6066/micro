using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Data only (no model change): the workload scope the OpenShip API uses to revoke active
    /// agent root grants automatically (Zero Trust 3.4). Production never runs the startup seeder.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261128100000_AddAgentRootRevokeScope")]
    public partial class AddAgentRootRevokeScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO openiddict_scopes (id, concurrency_token, name, display_name, resources, is_deleted, created_at)
                SELECT gen_random_uuid()::text, gen_random_uuid()::text, 'openship.agent.root.revoke',
                       'His.Hope - OPENSHIP.AGENT.ROOT.REVOKE', '["his-hope-services"]', FALSE, now()
                WHERE NOT EXISTS (SELECT 1 FROM openiddict_scopes WHERE name = 'openship.agent.root.revoke');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM openiddict_scopes WHERE name = 'openship.agent.root.revoke';");
        }
    }
}
