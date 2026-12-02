using His.Hope.AspNetCore.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace His.Hope.Persistence.Tenancy.Rls;

/// <summary>Where fan-out jobs read the tenants that have work (ADR 019 §5/§6).</summary>
public enum TenantRlsCrossTenantSource
{
    /// <summary>Nothing configured: jobs fall back to <see cref="TenantRlsOptions.FallbackTenants"/>.</summary>
    None,

    /// <summary><see cref="TenantRlsOptions.CrossTenantVaultRole"/>: a Vault dynamic login of the read-only role.</summary>
    VaultRole,

    /// <summary><see cref="TenantRlsOptions.CrossTenantConnectionName"/>: a static connection string name.</summary>
    ConnectionName,
}

/// <summary>
/// Opens the read-only cross-tenant connection used ONLY by fan-out discovery queries (ADR 019 §6:
/// "which tenants have due work"). Each tenant's work then runs on the service connection inside
/// <see cref="HisHopeTenantScope.Begin"/>.
/// </summary>
/// <remarks>
/// <para>With <see cref="TenantRlsOptions.CrossTenantVaultRole"/> the context connects to the same
/// host, database and TLS settings as the service's default connection, but with credentials leased
/// from <c>database/creds/&lt;role&gt;</c> (a login whose role is <c>&lt;db&gt;_cross_tenant</c>, read-only by
/// grant and by the SELECT-only <c>tenant_cross_read</c> policy). Leases are cached, renewed and
/// invalidated by the same Vault resolver as the service login. The <c>app.tenant_key</c>
/// interceptor is deliberately not added: the role sees every tenant through its own policy and
/// cannot write.</para>
/// <para>The Vault role wins over <see cref="TenantRlsOptions.CrossTenantConnectionName"/>, which
/// keeps its previous behaviour (resolved through the service's tenant-aware factory).</para>
/// </remarks>
public sealed class TenantRlsCrossTenantDbContextFactory<TContext> where TContext : DbContext
{
    private readonly IServiceProvider _serviceProvider;
    private readonly TenantRlsOptions _options;
    private readonly string _serviceName;
    private readonly Action<NpgsqlDbContextOptionsBuilder>? _configureNpgsql;
    private readonly Lazy<DbContextOptions<TContext>> _vaultRoleOptions;

    public TenantRlsCrossTenantDbContextFactory(
        IServiceProvider serviceProvider,
        IOptions<TenantRlsOptions> options,
        string serviceName,
        Action<NpgsqlDbContextOptionsBuilder>? configureNpgsql = null)
    {
        _serviceProvider = serviceProvider;
        _options = options.Value;
        _serviceName = serviceName;
        _configureNpgsql = configureNpgsql;
        _vaultRoleOptions = new Lazy<DbContextOptions<TContext>>(BuildVaultRoleOptions, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public TenantRlsCrossTenantSource Source =>
        !string.IsNullOrWhiteSpace(_options.CrossTenantVaultRole) ? TenantRlsCrossTenantSource.VaultRole
        : !string.IsNullOrWhiteSpace(_options.CrossTenantConnectionName) ? TenantRlsCrossTenantSource.ConnectionName
        : TenantRlsCrossTenantSource.None;

    /// <summary>
    /// A context on the cross-tenant login, or <c>null</c> when nothing is configured. Runs outside
    /// any tenant scope; callers use it for discovery reads only.
    /// </summary>
    public TContext? CreateDbContext() => Source switch
    {
        TenantRlsCrossTenantSource.VaultRole =>
            (TContext)Activator.CreateInstance(typeof(TContext), _vaultRoleOptions.Value)!,
        TenantRlsCrossTenantSource.ConnectionName =>
            _serviceProvider.GetRequiredService<IHisHopeDbContextFactory<TContext>>()
                .CreateDbContextForConnection(_options.CrossTenantConnectionName!.Trim()),
        _ => null,
    };

    private DbContextOptions<TContext> BuildVaultRoleOptions()
    {
        var role = _options.CrossTenantVaultRole!.Trim();
        var placement = _serviceProvider.GetRequiredService<ITenantPlacementRegistry>();
        var connections = _serviceProvider.GetRequiredService<TenantPlacementConnectionResolver>();
        var connectionName = placement.GetDefaultConnectionName(_serviceName);
        var connectionString = connections.ResolveConnectionStringByName(connectionName, _serviceName);
        return (DbContextOptions<TContext>)new DbContextOptionsBuilder<TContext>()
            .UseHisHopeNpgsqlWithVaultRole(
                _serviceProvider,
                _serviceProvider.GetRequiredService<IConfiguration>(),
                connectionString,
                connectionName + ":cross-tenant",
                role,
                _configureNpgsql)
            .Options;
    }
}

public static class TenantRlsCrossTenantServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="TenantRlsCrossTenantDbContextFactory{TContext}"/> for the service's
    /// default connection. Nothing is resolved until a fan-out job asks for a context.
    /// </summary>
    public static IServiceCollection AddHisHopeTenantRlsCrossTenantDbContextFactory<TContext>(
        this IServiceCollection services,
        string serviceName,
        Action<NpgsqlDbContextOptionsBuilder>? configureNpgsql = null)
        where TContext : DbContext
    {
        services.AddSingleton(sp => new TenantRlsCrossTenantDbContextFactory<TContext>(
            sp,
            sp.GetRequiredService<IOptions<TenantRlsOptions>>(),
            serviceName,
            configureNpgsql));
        return services;
    }
}
