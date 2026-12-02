using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Keyed audit chain. <c>integrity_key_id</c> names the HMAC-SHA256 key that produced a row's
    /// <c>integrity_hash</c>; null keeps the legacy unkeyed SHA-256 link, which is what every
    /// existing row and every new row uses until <c>Audit:Integrity:Mode=Hmac</c> is set. Nullable
    /// column without default: no rewrite of existing rows (audit_logs is append-only), and the
    /// verifier checks old rows with the old scheme. Production never runs migrations at startup.
    /// </summary>
    [DbContext(typeof(IdentityDbContext))]
    [Migration("20261202100000_AddAuditLogIntegrityKeyId")]
    public partial class AddAuditLogIntegrityKeyId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "integrity_key_id",
                table: "audit_logs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "integrity_key_id",
                table: "audit_logs");
        }
    }
}
