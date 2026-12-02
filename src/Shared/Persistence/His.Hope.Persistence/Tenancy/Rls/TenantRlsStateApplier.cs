using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace His.Hope.Persistence.Tenancy.Rls;

/// <summary>Outcome of one <see cref="TenantRlsStateApplier"/> run.</summary>
public sealed record TenantRlsStateResult(
    bool Enforced,
    IReadOnlyList<string> ChangedTables,
    IReadOnlyList<string> CrossTenantPolicyCreatedTables);

/// <summary>
/// Runtime switch for RLS enforcement (ADR 019 P1). Migrations create the policies with
/// <see cref="TenantRlsEnforcement.PoliciesOnly"/>; this applier, run by the migration path
/// after <c>Migrate()</c>, makes every tenant-scoped table match <c>TenantRls:Enforce</c>:
/// ENABLE + FORCE when true, NO FORCE + DISABLE when false.
/// </summary>
/// <remarks>
/// <para>Only tables whose state differs are altered, so with enforcement off on a database
/// that never had it the applier only reads <c>pg_class</c> (no ACCESS EXCLUSIVE locks).</para>
/// <para>It runs as the table owner (the service runtime role in production) inside one
/// transaction. Enabling refuses to proceed when a tenant-scoped table has no
/// <c>tenant_isolation</c> policy, because RLS without a policy denies every row.</para>
/// <para>When the cross-tenant group role exists it also adds a missing
/// <c>tenant_cross_read</c> policy, covering a role created after the migration ran.</para>
/// </remarks>
public static class TenantRlsStateApplier
{
    public static Task<TenantRlsStateResult> ApplyAsync(
        DbContext db,
        bool enforce,
        string? crossTenantRole,
        ILogger? logger = null,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(
            db,
            db.GetService<IDesignTimeModel>().Model.GetTenantScopedTables(),
            enforce,
            crossTenantRole,
            logger,
            cancellationToken);

    public static async Task<TenantRlsStateResult> ApplyAsync(
        DbContext db,
        IReadOnlyList<TenantScopedTable> tables,
        bool enforce,
        string? crossTenantRole,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        var changed = new List<string>();
        var crossCreated = new List<string>();
        if (tables.Count == 0)
            return new TenantRlsStateResult(enforce, changed, crossCreated);

        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            changed.Clear();
            crossCreated.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var connection = db.Database.GetDbConnection();
            var dbTransaction = transaction.GetDbTransaction();
            var states = await ReadStatesAsync(connection, dbTransaction, cancellationToken);
            var roleExists = enforce && await CrossTenantRoleExistsAsync(connection, dbTransaction, crossTenantRole, cancellationToken);

            foreach (var table in tables)
            {
                var key = (table.Schema, table.Table);
                if (!states.TryGetValue(key, out var state))
                    throw new InvalidOperationException(
                        $"Tenant-scoped table '{table.Table}' does not exist; apply the migrations before the RLS state.");

                if (enforce)
                {
                    if (!state.HasIsolationPolicy)
                        throw new InvalidOperationException(
                            $"Tenant-scoped table '{table.Table}' has no {TenantRlsSql.IsolationPolicyName} policy; " +
                            "add EnableTenantRls to a migration before enforcing row-level security.");
                    if (roleExists && !state.HasCrossReadPolicy)
                    {
                        await ExecuteAsync(connection, dbTransaction,
                            TenantRlsSql.EnsureCrossTenantReadPolicy(table.Table, table.Schema, crossTenantRole), cancellationToken);
                        crossCreated.Add(table.Table);
                    }

                    if (state.Enabled && state.Forced)
                        continue;
                }
                else if (!state.Enabled && !state.Forced)
                {
                    continue;
                }

                await ExecuteAsync(connection, dbTransaction,
                    TenantRlsSql.SetEnforcement(table.Table, table.Schema, enforce), cancellationToken);
                changed.Add(table.Table);
            }

            await transaction.CommitAsync(cancellationToken);
        });

        if (changed.Count > 0 || crossCreated.Count > 0)
            logger?.LogWarning(
                "Tenant row-level security {State} on {ChangedCount} tables ({ChangedTables}); cross-tenant read policy added on {CrossCount} tables",
                enforce ? "enforced" : "disabled", changed.Count, string.Join(",", changed), crossCreated.Count);
        else
            logger?.LogInformation(
                "Tenant row-level security already {State} on {TableCount} tenant-scoped tables",
                enforce ? "enforced" : "disabled", tables.Count);

        return new TenantRlsStateResult(enforce, changed.ToArray(), crossCreated.ToArray());
    }

    private sealed record TableState(bool Enabled, bool Forced, bool HasIsolationPolicy, bool HasCrossReadPolicy);

    private static async Task<Dictionary<(string?, string), TableState>> ReadStatesAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT n.nspname, c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = '{TenantRlsSql.IsolationPolicyName}'),
                   EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = '{TenantRlsSql.CrossTenantReadPolicyName}'),
                   n.nspname = current_schema()
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema')
            """;
        var states = new Dictionary<(string?, string), TableState>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var state = new TableState(reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5));
            states[(reader.GetString(0), reader.GetString(1))] = state;
            // EF models usually leave the schema unset: match those against the current schema.
            if (reader.GetBoolean(6))
                states[(null, reader.GetString(1))] = state;
        }

        return states;
    }

    private static async Task<bool> CrossTenantRoleExistsAsync(
        DbConnection connection,
        DbTransaction transaction,
        string? crossTenantRole,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = COALESCE(NULLIF(@role, ''), current_database() || '_cross_tenant'))";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "role";
        parameter.Value = crossTenantRole?.Trim() ?? string.Empty;
        command.Parameters.Add(parameter);
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    private static async Task ExecuteAsync(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
