using System.Text;
using System.Text.RegularExpressions;

namespace His.Hope.Persistence.Tenancy.Rls;

/// <summary>What a migration does with the table's RLS switch besides creating the policies.</summary>
public enum TenantRlsEnforcement
{
    /// <summary>ENABLE + FORCE ROW LEVEL SECURITY in the migration itself.</summary>
    EnableAndForce,

    /// <summary>
    /// Create or refresh the policies only and leave ENABLE/FORCE untouched. The runtime
    /// switch (<see cref="TenantRlsStateApplier"/>) turns enforcement on or off.
    /// </summary>
    PoliciesOnly,
}

/// <summary>
/// SQL for the ADR 019 tenant policies. Every statement is idempotent so a migration can be
/// re-applied and the runtime applier can call the same code.
/// </summary>
public static partial class TenantRlsSql
{
    public const string IsolationPolicyName = "tenant_isolation";
    public const string CrossTenantReadPolicyName = "tenant_cross_read";
    public const string DefaultTenantColumn = "tenant_key";

    /// <summary>
    /// Policy predicate. <c>current_setting(…, true)</c> returns NULL when the setting was
    /// never set and <c>NULLIF</c> maps the interceptor's empty "no tenant" value to NULL too,
    /// so without a tenant the predicate is never true: 0 rows, every write refused (even a row
    /// with an empty tenant_key).
    /// </summary>
    public static string TenantPredicate(string tenantColumn = DefaultTenantColumn) =>
        $"{QuoteIdentifier(tenantColumn)} = NULLIF(current_setting('{TenantKeyConnectionInterceptor.SettingName}', true), '')";

    /// <summary>
    /// Creates (or replaces) <c>tenant_isolation</c> and, when the cross-tenant group role exists,
    /// the read-only <c>tenant_cross_read</c> policy; optionally enables and forces RLS.
    /// </summary>
    /// <param name="crossTenantRole">Group role for fan-out reads; <c>null</c> means the
    /// convention <c>current_database() || '_cross_tenant'</c>. The policy is created only if the
    /// role exists, so migrations do not fail on databases without it.</param>
    public static string EnableTenantRls(
        string table,
        string tenantColumn = DefaultTenantColumn,
        string? schema = null,
        string? crossTenantRole = null,
        TenantRlsEnforcement enforcement = TenantRlsEnforcement.EnableAndForce)
    {
        var target = QualifiedName(table, schema);
        var predicate = TenantPredicate(tenantColumn);
        var sql = new StringBuilder();
        if (enforcement == TenantRlsEnforcement.EnableAndForce)
            sql.Append(SetEnforcement(table, schema, enforce: true));
        sql.AppendLine($"DROP POLICY IF EXISTS {IsolationPolicyName} ON {target};");
        sql.AppendLine($"CREATE POLICY {IsolationPolicyName} ON {target} AS PERMISSIVE FOR ALL");
        sql.AppendLine($"    USING ({predicate})");
        sql.AppendLine($"    WITH CHECK ({predicate});");
        sql.AppendLine($"DROP POLICY IF EXISTS {CrossTenantReadPolicyName} ON {target};");
        sql.Append(EnsureCrossTenantReadPolicy(table, schema, crossTenantRole));
        return sql.ToString();
    }

    /// <summary>Turns RLS off for the table and removes both policies.</summary>
    public static string DisableTenantRls(string table, string? schema = null)
    {
        var target = QualifiedName(table, schema);
        return SetEnforcement(table, schema, enforce: false) +
               $"DROP POLICY IF EXISTS {CrossTenantReadPolicyName} ON {target};\n" +
               $"DROP POLICY IF EXISTS {IsolationPolicyName} ON {target};\n";
    }

    /// <summary>ENABLE + FORCE, or NO FORCE + DISABLE. Policies are not touched.</summary>
    public static string SetEnforcement(string table, string? schema, bool enforce)
    {
        var target = QualifiedName(table, schema);
        return enforce
            ? $"ALTER TABLE {target} ENABLE ROW LEVEL SECURITY;\nALTER TABLE {target} FORCE ROW LEVEL SECURITY;\n"
            : $"ALTER TABLE {target} NO FORCE ROW LEVEL SECURITY;\nALTER TABLE {target} DISABLE ROW LEVEL SECURITY;\n";
    }

    /// <summary>
    /// Creates <c>tenant_cross_read</c> FOR SELECT TO the cross-tenant role when the role exists
    /// and the policy does not. Never grants writes: cross-tenant work is read-only.
    /// </summary>
    public static string EnsureCrossTenantReadPolicy(string table, string? schema = null, string? crossTenantRole = null)
    {
        var roleExpression = string.IsNullOrWhiteSpace(crossTenantRole)
            ? "current_database() || '_cross_tenant'"
            : QuoteLiteral(crossTenantRole.Trim());
        var schemaExpression = schema is null ? "current_schema()" : QuoteLiteral(schema);
        return $"""
            DO $tenant_rls$
            DECLARE
                cross_role text := {roleExpression};
                target_schema text := {schemaExpression};
            BEGIN
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = cross_role)
                   AND NOT EXISTS (
                       SELECT 1 FROM pg_policies
                       WHERE schemaname = target_schema AND tablename = {QuoteLiteral(table)}
                         AND policyname = '{CrossTenantReadPolicyName}') THEN
                    EXECUTE format('CREATE POLICY {CrossTenantReadPolicyName} ON %I.%I AS PERMISSIVE FOR SELECT TO %I USING (true)',
                        target_schema, {QuoteLiteral(table)}, cross_role);
                END IF;
            END
            $tenant_rls$;

            """;
    }

    /// <summary>
    /// Runs a cross-tenant data statement (backfill, re-key) under RLS without a bypass role:
    /// the owner switches the tables to NO FORCE for the duration of the migration transaction,
    /// runs the SQL as an owner that RLS no longer applies to, and restores FORCE only on tables
    /// that had it. DDL is transactional, so other sessions never observe NO FORCE. Must run
    /// inside the migration transaction (the default for EF migrations) as the table owner.
    /// </summary>
    public static string WithTenantRlsSuspended(IReadOnlyCollection<string> tables, string sql, string? schema = null)
    {
        if (tables.Count == 0)
            throw new ArgumentException("At least one table is required.", nameof(tables));
        if (string.IsNullOrWhiteSpace(sql))
            throw new ArgumentException("SQL is required.", nameof(sql));

        var builder = new StringBuilder();
        foreach (var table in tables)
        {
            var target = QualifiedName(table, schema);
            var marker = RestoreMarker(table);
            // Remember FORCE in a transaction-local setting before switching it off.
            builder.AppendLine(
                $"SELECT set_config('{marker}', relforcerowsecurity::text, true) FROM pg_class WHERE oid = {QuoteLiteral(target)}::regclass;");
            builder.AppendLine($"ALTER TABLE {target} NO FORCE ROW LEVEL SECURITY;");
        }

        builder.AppendLine(sql.TrimEnd().TrimEnd(';') + ";");
        foreach (var table in tables)
        {
            var target = QualifiedName(table, schema);
            builder.AppendLine($"""
                DO $tenant_rls$
                BEGIN
                    IF current_setting('{RestoreMarker(table)}', true) = 'true' THEN
                        EXECUTE {QuoteLiteral($"ALTER TABLE {target} FORCE ROW LEVEL SECURITY")};
                    END IF;
                END
                $tenant_rls$;
                """);
        }

        return builder.ToString();
    }

    public static string QuoteIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            throw new ArgumentException("Identifier is required.", nameof(identifier));
        return "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    public static string QuoteLiteral(string value) =>
        "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    public static string QualifiedName(string table, string? schema) =>
        schema is null ? QuoteIdentifier(table) : $"{QuoteIdentifier(schema)}.{QuoteIdentifier(table)}";

    private static string RestoreMarker(string table) =>
        "his_hope_rls.force_" + NonIdentifierCharacters().Replace(table.ToLowerInvariant(), "_");

    [GeneratedRegex("[^a-z0-9_]")]
    private static partial Regex NonIdentifierCharacters();
}
