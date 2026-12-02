using System.Data.Common;
using His.Hope.Secrets;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace His.Hope.Persistence;

/// <summary>
/// Refreshes leased Vault database credentials before EF Core opens a connection.
/// </summary>
public sealed class VaultDatabaseCredentialRefreshInterceptor : DbConnectionInterceptor
{
    private readonly Func<string> _resolve;
    private readonly Action _invalidate;

    /// <summary>The service's own login: <c>Vault:Database:Role</c> (or the per-connection default role).</summary>
    public VaultDatabaseCredentialRefreshInterceptor(
        IVaultDatabaseConnectionStringResolver resolver,
        string configuredConnectionString,
        string connectionName)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolve = () => resolver.Resolve(configuredConnectionString, connectionName);
        _invalidate = () => resolver.Invalidate(connectionName);
    }

    /// <summary>
    /// A secondary login leased from an explicitly named Vault role (for example the read-only
    /// <c>&lt;db&gt;_cross_tenant</c> role); same refresh and invalidation behaviour.
    /// </summary>
    public static VaultDatabaseCredentialRefreshInterceptor ForRole(
        IVaultDatabaseRoleCredentialResolver resolver,
        string configuredConnectionString,
        string vaultRole)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentException.ThrowIfNullOrWhiteSpace(vaultRole);
        return new VaultDatabaseCredentialRefreshInterceptor(
            () => resolver.ResolveForRole(configuredConnectionString, vaultRole),
            () => resolver.InvalidateRole(vaultRole));
    }

    private VaultDatabaseCredentialRefreshInterceptor(Func<string> resolve, Action invalidate)
    {
        _resolve = resolve;
        _invalidate = invalidate;
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result)
    {
        RefreshConnectionString(connection);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        RefreshConnectionString(connection);
        return ValueTask.FromResult(result);
    }

    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData)
    {
        InvalidateRejectedCredential(eventData.Exception);
    }

    public override Task ConnectionFailedAsync(
        DbConnection connection,
        ConnectionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        InvalidateRejectedCredential(eventData.Exception);
        return Task.CompletedTask;
    }

    private void RefreshConnectionString(DbConnection connection)
    {
        var resolvedConnectionString = _resolve();
        if (!string.Equals(connection.ConnectionString, resolvedConnectionString, StringComparison.Ordinal))
            connection.ConnectionString = resolvedConnectionString;
    }

    private void InvalidateRejectedCredential(Exception exception)
    {
        if (exception is PostgresException { SqlState: PostgresErrorCodes.InvalidPassword })
            _invalidate();
    }
}
