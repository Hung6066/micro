using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using His.Hope.AspNetCore.Tenancy;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace His.Hope.Persistence.Tenancy.Rls;

/// <summary>
/// Sets the PostgreSQL session setting <c>app.tenant_key</c> every time EF Core opens a
/// connection (ADR 019 §4). Row-level security policies compare <c>tenant_key</c> with it.
/// </summary>
/// <remarks>
/// <para>The tenant comes from <see cref="HisHopeTenantScope.Current"/>: the request tenant set
/// by <c>UseHisHopeTenantScope</c>, or an explicit <see cref="HisHopeTenantScope.Begin"/> in
/// background jobs and consumers. Without a tenant it sets an empty string, which the policy
/// treats as "no tenant" (0 rows, writes refused).</para>
/// <para>The value is session-level (<c>is_local = false</c>) because EF opens the connection
/// before any transaction starts. It must not survive the connection's return to the pool:
/// Npgsql's default <c>No Reset On Close=false</c> issues <c>DISCARD ALL</c>/<c>RESET ALL</c>
/// before the next user, and <see cref="TenantRlsConnectionGuard"/> refuses connection strings
/// that disable it. The setting is also rewritten on every open, so EF users never inherit a
/// stale value.</para>
/// <para>Cost: one parameterized round trip per open by EF (sub-millisecond on a pooled
/// connection). That extra round trip right before a large query exposed a TCP delayed-ACK
/// stall (~40 ms) when Npgsql's default 8 KiB write buffer split the query into several socket
/// writes. The interceptor therefore raises <c>Write Buffer Size</c> to at least
/// <see cref="MinimumWriteBufferSize"/> on every connection it opens (ADR 019 P2), so typical
/// EF commands, including large id-array lookups, leave in one write.</para>
/// </remarks>
public sealed class TenantKeyConnectionInterceptor : DbConnectionInterceptor
{
    public const string SettingName = "app.tenant_key";
    internal const string SetTenantSql = "SELECT set_config('app.tenant_key', @tenant_key, false)";
    internal const string TenantParameterName = "tenant_key";

    /// <summary>
    /// Smallest Npgsql write buffer used on RLS connections (64 KiB; Npgsql's default is 8 KiB).
    /// The buffer is allocated per physical connection, so a pool of 20 costs about 1.3 MiB.
    /// </summary>
    public const int MinimumWriteBufferSize = 64 * 1024;

    private readonly Func<string?> _tenantAccessor;
    private readonly ConcurrentDictionary<string, bool> _checkedConnectionStrings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _tunedConnectionStrings = new(StringComparer.Ordinal);

    public TenantKeyConnectionInterceptor()
        : this(static () => HisHopeTenantScope.Current)
    {
    }

    /// <summary>Test seam: supplies the current tenant instead of <see cref="HisHopeTenantScope"/>.</summary>
    public TenantKeyConnectionInterceptor(Func<string?> tenantAccessor) =>
        _tenantAccessor = tenantAccessor ?? throw new ArgumentNullException(nameof(tenantAccessor));

    /// <summary>The value written to <c>app.tenant_key</c>: the trimmed tenant, or empty (fail closed).</summary>
    public string ResolveTenantKey()
    {
        var tenant = _tenantAccessor();
        return string.IsNullOrWhiteSpace(tenant) ? string.Empty : tenant.Trim();
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        EnsureWriteBufferSize(connection);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        EnsureWriteBufferSize(connection);
        return ValueTask.FromResult(result);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        EnsurePoolResets(connection);
        using var command = CreateSetTenantCommand(connection);
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        EnsurePoolResets(connection);
        await using var command = CreateSetTenantCommand(connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal DbCommand CreateSetTenantCommand(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = SetTenantSql;
        command.CommandType = CommandType.Text;
        var parameter = command.CreateParameter();
        parameter.ParameterName = TenantParameterName;
        parameter.DbType = DbType.String;
        parameter.Value = ResolveTenantKey();
        command.Parameters.Add(parameter);
        return command;
    }

    /// <summary>
    /// Raises the write buffer of the connection about to open. The options-time rewrite in
    /// <c>UseHisHopeTenantRls</c> already covers the configured connection string; this covers a
    /// string replaced at open time (Vault credential refresh, which runs earlier in the chain).
    /// An unchanged string is never reassigned, so a password-stripped string of a connection
    /// that was opened before is left alone.
    /// </summary>
    private void EnsureWriteBufferSize(DbConnection connection)
    {
        if (connection.State != ConnectionState.Closed)
            return;
        var current = connection.ConnectionString;
        if (string.IsNullOrWhiteSpace(current))
            return;
        var tuned = _tunedConnectionStrings.GetOrAdd(current, static value => TenantRlsConnectionGuard.WithMinimumWriteBufferSize(value));
        if (!ReferenceEquals(tuned, current) && !string.Equals(tuned, current, StringComparison.Ordinal))
            connection.ConnectionString = tuned;
    }

    private void EnsurePoolResets(DbConnection connection)
    {
        // The connection string can change at open time (Vault credential refresh), so check
        // what was actually opened; the result is cached per connection string.
        var connectionString = connection.ConnectionString;
        if (_checkedConnectionStrings.ContainsKey(connectionString))
            return;
        TenantRlsConnectionGuard.EnsurePoolResetsSessionState(connectionString);
        _checkedConnectionStrings.TryAdd(connectionString, true);
    }
}

/// <summary>
/// Refuses Npgsql connection strings whose pool would hand a connection to the next user
/// without resetting session state, which would leak <c>app.tenant_key</c> across tenants.
/// </summary>
public static class TenantRlsConnectionGuard
{
    public static void EnsurePoolResetsSessionState(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return;

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            // Not a key/value Npgsql connection string (for example a URI normalized later);
            // the interceptor re-checks the string that is actually opened.
            return;
        }

        if (builder.NoResetOnClose)
            throw new InvalidOperationException(
                "Tenant row-level security requires the Npgsql pool to reset session state when a " +
                "connection is returned ('No Reset On Close' must be false); otherwise app.tenant_key " +
                "would leak to the next pool user.");
    }

    /// <summary>
    /// Returns the connection string with <c>Write Buffer Size</c> raised to at least
    /// <see cref="TenantKeyConnectionInterceptor.MinimumWriteBufferSize"/> (ADR 019 P2). A string
    /// that already has a large enough buffer, or that is not an Npgsql key/value string, is
    /// returned unchanged (same instance).
    /// </summary>
    public static string WithMinimumWriteBufferSize(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return connectionString;

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            return connectionString;
        }

        if (builder.WriteBufferSize >= TenantKeyConnectionInterceptor.MinimumWriteBufferSize)
            return connectionString;
        builder.WriteBufferSize = TenantKeyConnectionInterceptor.MinimumWriteBufferSize;
        return builder.ConnectionString;
    }
}
