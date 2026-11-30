using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace His.Hope.IdentityService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Database access for people (openship docs/security/db-access-design.md, part A): catalog,
    /// grants and approvals, column masking rules and the gateway's statement audit. Production never
    /// runs the startup seeder, so the data this needs ships here too: the approver and reader groups,
    /// the <c>openship.db-access.gateway</c> scope, the confidential client
    /// <c>openship-db-access-gateway</c> (no secret: an admin rotates one in admin-app) with its IAM
    /// workload role, the two databases whose names are confirmed, and the 2.8 column labels of
    /// the IdentityService database.
    /// </summary>
    public partial class AddDbAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "db_access_approvals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    grant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approver_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approver_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    with_passkey = table.Column<bool>(type: "boolean", nullable: false),
                    decided_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_db_access_approvals", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "db_access_audit_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    time = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    grant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    grant_id_raw = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    user_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    db = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    source_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    statement_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    statement_normalized = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    statement_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    rows_returned = table.Column<long>(type: "bigint", nullable: false),
                    rows_affected = table.Column<long>(type: "bigint", nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    block_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    masked = table.Column<bool>(type: "boolean", nullable: false),
                    export_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    client_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_db_access_audit_records", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "db_access_databases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    display_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    service = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    data_class = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    approver_group_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    added_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    added_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    changed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    changed_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_db_access_databases", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "db_access_grants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    database_id = table.Column<Guid>(type: "uuid", nullable: false),
                    db_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    data_class = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    export = table.Column<bool>(type: "boolean", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ticket_ref = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    required_approvals = table.Column<int>(type: "integer", nullable: false),
                    requires_passkey = table.Column<bool>(type: "boolean", nullable: false),
                    break_glass = table.Column<bool>(type: "boolean", nullable: false),
                    approver_group_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    pending_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    activated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    close_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_db_access_grants", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "db_column_classification",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    db = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    schema_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    table_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    column_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    label = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    mask = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    changed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    changed_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_db_column_classification", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "db_column_classification_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    db = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    schema_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    table_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    column_name = table.Column<string>(type: "character varying(63)", maxLength: 63, nullable: false),
                    label = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    mask = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true, defaultValueSql: "CURRENT_TIMESTAMP"),
                    created_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: true, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_db_column_classification_changes", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_db_access_approvals_grant_id_approver_id",
                table: "db_access_approvals",
                columns: new[] { "grant_id", "approver_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_db_access_audit_records_db_time",
                table: "db_access_audit_records",
                columns: new[] { "db", "time" });

            migrationBuilder.CreateIndex(
                name: "ix_db_access_audit_records_grant_id_time",
                table: "db_access_audit_records",
                columns: new[] { "grant_id", "time" });

            migrationBuilder.CreateIndex(
                name: "ix_db_access_audit_records_time",
                table: "db_access_audit_records",
                column: "time");

            migrationBuilder.CreateIndex(
                name: "ix_db_access_databases_name",
                table: "db_access_databases",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_db_access_grants_requested_by_database_id_status",
                table: "db_access_grants",
                columns: new[] { "requested_by", "database_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_db_access_grants_status_expires_at",
                table: "db_access_grants",
                columns: new[] { "status", "expires_at" });

            migrationBuilder.CreateIndex(
                name: "ix_db_column_classification_db_schema_name_table_name_column_n",
                table: "db_column_classification",
                columns: new[] { "db", "schema_name", "table_name", "column_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_db_column_classification_changes_status_requested_at",
                table: "db_column_classification_changes",
                columns: new[] { "status", "requested_at" });

            // Groups live in the operator tenant (nacoms-group). Members are added in admin-app.
            migrationBuilder.Sql("""
                INSERT INTO iam_groups (id, key, display_name, scope_id, is_active, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), g.key, g.display_name, s.id, TRUE, now(), 'migration:AddDbAccess', FALSE
                FROM (VALUES ('openship-db-approvers', 'OpenShip DB access approvers'),
                             ('openship-db-readers', 'OpenShip DB readers (self-service read on public/internal)')) AS g(key, display_name)
                CROSS JOIN (SELECT id FROM iam_scopes WHERE key = 'nacoms-group' ORDER BY created_at LIMIT 1) AS s
                WHERE NOT EXISTS (SELECT 1 FROM iam_groups x WHERE x.key = g.key);
                """);

            migrationBuilder.Sql("""
                INSERT INTO openiddict_scopes (id, concurrency_token, name, display_name, resources, is_deleted, created_at)
                SELECT gen_random_uuid()::text, gen_random_uuid()::text, 'openship.db-access.gateway',
                       'His.Hope - OPENSHIP.DB-ACCESS.GATEWAY', '["his-hope-services"]', FALSE, now()
                WHERE NOT EXISTS (SELECT 1 FROM openiddict_scopes WHERE name = 'openship.db-access.gateway');
                """);

            // Confidential client_credentials client of db-access-gateway. No secret here: an admin
            // rotates one in admin-app (Clients) and stores it in the gateway's Secret.
            migrationBuilder.Sql("""
                INSERT INTO openiddict_applications (id, application_type, client_id, client_secret, client_type, concurrency_token,
                    consent_type, display_name, permissions, redirect_uris, post_logout_redirect_uris, requirements, settings,
                    is_deleted, created_at, created_by)
                SELECT gen_random_uuid()::text, 'web', 'openship-db-access-gateway', NULL, 'confidential', gen_random_uuid()::text,
                       'implicit', 'OpenShip db-access-gateway',
                       '["ept:token","gt:client_credentials","scp:openship.db-access.gateway"]', '[]', '[]', '[]', '{}',
                       FALSE, now(), 'migration:AddDbAccess'
                WHERE NOT EXISTS (SELECT 1 FROM openiddict_applications WHERE client_id = 'openship-db-access-gateway');
                """);

            // client_credentials needs an active IAM workload role trusting the client; the audience
            // is the shared services audience (as for openship-console-gateway).
            migrationBuilder.Sql("""
                INSERT INTO iam_workload_roles (id, key, display_name, scope_id, audience, trust_policy_json, permissions_json,
                    max_session_seconds, is_active, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), 'openship-db-access-gateway', 'OpenShip db-access-gateway', s.id, 'his-hope-services',
                       '{"principals":["openship-db-access-gateway"]}', '[]', 900, TRUE, now(), 'migration:AddDbAccess', FALSE
                FROM (SELECT id FROM iam_scopes WHERE key = 'nacoms-group' ORDER BY created_at LIMIT 1) AS s
                WHERE NOT EXISTS (SELECT 1 FROM iam_workload_roles WHERE key = 'openship-db-access-gateway');
                """);

            // Catalog: the databases whose full names are confirmed (2.8 table 3.1). Others are added in admin-app.
            migrationBuilder.Sql("""
                INSERT INTO db_access_databases (id, name, display_name, service, data_class, approver_group_key, is_active,
                    added_at, added_by_email, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), d.name, d.display_name, d.service, d.data_class, NULL, TRUE, now(), 'migration:AddDbAccess',
                       now(), 'migration:AddDbAccess', FALSE
                FROM (VALUES ('osdb_deb8aec8c19423482fff1572ce539bd2', 'IdentityService', 'IdentityService', 'secret'),
                             ('osdb_bf422962c66fb81ed15531d03a46af77', 'ContentService', 'contentservice', 'sensitive')) AS d(name, display_name, service, data_class)
                WHERE NOT EXISTS (SELECT 1 FROM db_access_databases x WHERE x.name = d.name);
                """);

            // 2.8 column labels of the IdentityService database (schema public), masked by the gateway.
            migrationBuilder.Sql("""
                INSERT INTO db_column_classification (id, db, schema_name, table_name, column_name, label, mask, changed_at,
                    changed_by_email, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), 'osdb_deb8aec8c19423482fff1572ce539bd2', 'public', c.t, c.c, c.label, c.mask, now(),
                       'migration:AddDbAccess', now(), 'migration:AddDbAccess', FALSE
                FROM (VALUES
                    ('asp_net_users', 'email', 'sensitive', 'partial'),
                    ('asp_net_users', 'normalized_email', 'sensitive', 'partial'),
                    ('asp_net_users', 'user_name', 'sensitive', 'partial'),
                    ('asp_net_users', 'normalized_user_name', 'sensitive', 'partial'),
                    ('asp_net_users', 'phone_number', 'sensitive', 'partial'),
                    ('asp_net_users', 'first_name', 'sensitive', 'full'),
                    ('asp_net_users', 'last_name', 'sensitive', 'full'),
                    ('asp_net_users', 'password_hash', 'secret', 'full'),
                    ('asp_net_users', 'security_stamp', 'secret', 'full'),
                    ('asp_net_users', 'trusted_device_token', 'secret', 'full'),
                    ('user_mfa', 'secret_key', 'secret', 'full'),
                    ('user_mfa', 'recovery_codes', 'secret', 'full'),
                    ('user_password_history', 'password_hash', 'secret', 'full'),
                    ('asp_net_user_tokens', 'value', 'secret', 'full'),
                    ('asp_net_user_logins', 'provider_key', 'sensitive', 'hash'),
                    ('openiddict_applications', 'client_secret', 'secret', 'full'),
                    ('openiddict_applications', 'json_web_key_set', 'secret', 'full'),
                    ('openiddict_tokens', 'payload', 'secret', 'full'),
                    ('openiddict_tokens', 'reference_id', 'secret', 'full'),
                    ('mobile_device_registrations', 'token_ciphertext', 'secret', 'full'),
                    ('mobile_device_registrations', 'token_hash', 'secret', 'hash'),
                    ('known_devices', 'device_token_hash', 'secret', 'hash'),
                    ('known_devices', 'last_ip_masked', 'sensitive', 'partial'),
                    ('passkey_credentials', 'credential_id', 'sensitive', 'hash'),
                    ('audit_logs', 'ip_address', 'sensitive', 'partial'),
                    ('security_events', 'ip_address', 'sensitive', 'partial')
                ) AS c(t, c, label, mask)
                WHERE NOT EXISTS (SELECT 1 FROM db_column_classification x
                                  WHERE x.db = 'osdb_deb8aec8c19423482fff1572ce539bd2' AND x.schema_name = 'public'
                                    AND x.table_name = c.t AND x.column_name = c.c);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM iam_workload_roles WHERE key = 'openship-db-access-gateway';");
            migrationBuilder.Sql("DELETE FROM openiddict_applications WHERE client_id = 'openship-db-access-gateway';");
            migrationBuilder.Sql("DELETE FROM openiddict_scopes WHERE name = 'openship.db-access.gateway';");
            migrationBuilder.Sql("DELETE FROM iam_group_memberships WHERE group_id IN (SELECT id FROM iam_groups WHERE key IN ('openship-db-approvers', 'openship-db-readers'));");
            migrationBuilder.Sql("DELETE FROM iam_groups WHERE key IN ('openship-db-approvers', 'openship-db-readers');");
            migrationBuilder.DropTable(
                name: "db_access_approvals");

            migrationBuilder.DropTable(
                name: "db_access_audit_records");

            migrationBuilder.DropTable(
                name: "db_access_databases");

            migrationBuilder.DropTable(
                name: "db_access_grants");

            migrationBuilder.DropTable(
                name: "db_column_classification");

            migrationBuilder.DropTable(
                name: "db_column_classification_changes");
        }
    }
}
