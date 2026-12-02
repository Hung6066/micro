using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace His.Hope.Persistence.Tenancy.Rls;

public static class TenantRlsServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="TenantRlsOptions"/> from <c>TenantRls</c> and registers the connection
    /// interceptor. Registration alone changes nothing: a DbContext opts in with
    /// <see cref="UseHisHopeTenantRls"/>, which is a no-op while <c>TenantRls:Enabled</c> is false.
    /// </summary>
    public static IServiceCollection AddHisHopeTenantRls(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<TenantRlsOptions>()
            .Bind(configuration.GetSection(TenantRlsOptions.SectionName))
            .Validate(
                options => !options.EnforceEffective || options.Enabled,
                "TenantRls:Enforce=true requires TenantRls:Enabled=true (enforcing RLS without app.tenant_key returns no rows).")
            .ValidateOnStart();
        services.AddSingleton<TenantKeyConnectionInterceptor>();
        return services;
    }

    /// <summary>
    /// Adds <see cref="TenantKeyConnectionInterceptor"/> when <c>TenantRls:Enabled</c> is true.
    /// Call after the provider (<c>UseHisHopeNpgsql</c>) is configured so the connection string
    /// can be checked: a pool that does not reset session state is refused immediately.
    /// </summary>
    public static DbContextOptionsBuilder UseHisHopeTenantRls(
        this DbContextOptionsBuilder optionsBuilder,
        IServiceProvider serviceProvider)
    {
        var options = serviceProvider.GetService<IOptions<TenantRlsOptions>>()?.Value;
        if (options is not { Enabled: true })
            return optionsBuilder;

        options.Validate();
        return optionsBuilder.UseHisHopeTenantRls(
            serviceProvider.GetService<TenantKeyConnectionInterceptor>() ?? new TenantKeyConnectionInterceptor());
    }

    public static DbContextOptionsBuilder<TContext> UseHisHopeTenantRls<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        IServiceProvider serviceProvider)
        where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)((DbContextOptionsBuilder)optionsBuilder).UseHisHopeTenantRls(serviceProvider);

    public static DbContextOptionsBuilder<TContext> UseHisHopeTenantRls<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        TenantKeyConnectionInterceptor interceptor)
        where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)((DbContextOptionsBuilder)optionsBuilder).UseHisHopeTenantRls(interceptor);

    /// <summary>Unconditionally adds the interceptor (tests and explicit wiring).</summary>
    public static DbContextOptionsBuilder UseHisHopeTenantRls(
        this DbContextOptionsBuilder optionsBuilder,
        TenantKeyConnectionInterceptor interceptor)
    {
        var relational = optionsBuilder.Options.Extensions.OfType<RelationalOptionsExtension>().FirstOrDefault();
        TenantRlsConnectionGuard.EnsurePoolResetsSessionState(relational?.ConnectionString);
        // ADR 019 P2: a 64 KiB write buffer keeps a large command in one socket write after the
        // set_config round trip (avoids a TCP delayed-ACK stall). Rewriting the configured string
        // here means the pool is created with it; the interceptor re-applies it at open time.
        if (relational?.ConnectionString is { } connectionString)
        {
            var tuned = TenantRlsConnectionGuard.WithMinimumWriteBufferSize(connectionString);
            if (!ReferenceEquals(tuned, connectionString))
                ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(relational.WithConnectionString(tuned));
        }

        return optionsBuilder.AddInterceptors(interceptor);
    }
}
