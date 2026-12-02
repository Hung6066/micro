using System.Net;
using System.Net.Http.Json;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Persistence;
using His.Hope.Persistence.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using His.Hope.Secrets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;

namespace His.Hope.Infrastructure.Tests;

/// <summary>ADR 019: the Vault-backed read-only cross-tenant login used by fan-out discovery.</summary>
public sealed class TenantRlsCrossTenantVaultTests
{
    private const string ServiceConnection =
        "Host=pg.internal;Port=5432;Database=osdb_mfg;Username=bootstrap;Password=bootstrap;SSL Mode=VerifyFull;Root Certificate=/etc/pki/ca.pem";

    [Fact]
    public void Role_resolver_leases_the_named_role_separately_from_the_service_role_and_renews_it()
    {
        var token = "token-one";
        var paths = new List<string>();
        var resolver = Resolver(() => token, paths, enabled: true);

        var service = resolver.Resolve(ServiceConnection, "ManufacturingDb");
        var cross = resolver.ResolveForRole(ServiceConnection, "osdb_mfg-cross-tenant");
        resolver.ResolveForRole(ServiceConnection, "osdb_mfg-cross-tenant").Should().Be(cross, "the lease is cached");

        paths.Should().Equal("/v1/database/creds/manufacturing-service-db", "/v1/database/creds/osdb_mfg-cross-tenant");
        new NpgsqlConnectionStringBuilder(service).Username.Should().Be("manufacturing-service-db-1");
        var crossSettings = new NpgsqlConnectionStringBuilder(cross);
        crossSettings.Username.Should().Be("osdb_mfg-cross-tenant-2");
        crossSettings.Host.Should().Be("pg.internal");
        crossSettings.Database.Should().Be("osdb_mfg");
        crossSettings.SslMode.Should().Be(SslMode.VerifyFull, "TLS settings come from the service connection");

        token = "token-two";
        resolver.ResolveForRole(ServiceConnection, "osdb_mfg-cross-tenant").Should().Contain("osdb_mfg-cross-tenant-3",
            "a lease issued under an old Vault token is renewed like the service lease");
        resolver.InvalidateRole("osdb_mfg-cross-tenant");
        resolver.ResolveForRole(ServiceConnection, "osdb_mfg-cross-tenant").Should().Contain("osdb_mfg-cross-tenant-4");
        resolver.Resolve(ServiceConnection, "ManufacturingDb").Should().Contain("manufacturing-service-db-5",
            "the service lease (token-one) is independent of the role lease");
    }

    [Fact]
    public void Role_resolver_refuses_a_named_role_when_vault_leasing_is_disabled()
    {
        var resolver = Resolver(() => "t", [], enabled: false);

        FluentActions.Invoking(() => resolver.ResolveForRole(ServiceConnection, "osdb_mfg-cross-tenant"))
            .Should().Throw<InvalidOperationException>().WithMessage("*Vault:Database:Enabled*");
    }

    [Fact]
    public void Role_refresh_interceptor_reapplies_the_lease_and_invalidates_only_rejected_passwords()
    {
        var fake = new FakeRoleResolver();
        var interceptor = VaultDatabaseCredentialRefreshInterceptor.ForRole(fake, ServiceConnection, "osdb_mfg-cross-tenant");
        using var connection = new NpgsqlConnection(ServiceConnection);

        interceptor.ConnectionOpening(connection, null!, default);
        new NpgsqlConnectionStringBuilder(connection.ConnectionString).Username.Should().Be("cross-1");

        var rejected = new ConnectionErrorEventData(null!, (_, _) => string.Empty, connection, null!, Guid.Empty,
            new PostgresException("password authentication failed", "ERROR", "FATAL", "28P01"), false, DateTimeOffset.UtcNow, TimeSpan.Zero);
        interceptor.ConnectionFailed(connection, rejected);
        var network = new ConnectionErrorEventData(null!, (_, _) => string.Empty, connection, null!, Guid.Empty,
            new NpgsqlException("refused"), false, DateTimeOffset.UtcNow, TimeSpan.Zero);
        interceptor.ConnectionFailed(connection, network);

        fake.Invalidated.Should().Equal("osdb_mfg-cross-tenant");
    }

    [Fact]
    public void Vault_role_wins_and_opens_the_service_database_with_the_role_login_and_without_app_tenant_key()
    {
        var fake = new FakeRoleResolver();
        using var provider = Provider(new TenantRlsOptions
        {
            Enabled = true,
            CrossTenantVaultRole = "osdb_mfg-cross-tenant",
            CrossTenantConnectionName = "ManufacturingCrossTenantDb",
        }, fake);
        var factory = provider.GetRequiredService<TenantRlsCrossTenantDbContextFactory<ProbeContext>>();

        factory.Source.Should().Be(TenantRlsCrossTenantSource.VaultRole);
        using var db = factory.CreateDbContext()!;

        var settings = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
        settings.Username.Should().Be("cross-1");
        settings.Host.Should().Be("pg.internal");
        settings.Database.Should().Be("osdb_mfg");
        settings.SslMode.Should().Be(SslMode.VerifyFull);
        fake.Roles.Should().OnlyContain(role => role == "osdb_mfg-cross-tenant");

        var interceptors = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!.Interceptors ?? [];
        interceptors.OfType<TenantKeyConnectionInterceptor>().Should().BeEmpty("the cross-tenant role is read-only and sees every tenant by policy");
        interceptors.OfType<VaultDatabaseCredentialRefreshInterceptor>().Should().ContainSingle();

        using var second = factory.CreateDbContext()!;
        fake.Roles.Should().HaveCount(1, "options are built once; later opens refresh through the interceptor");
    }

    [Fact]
    public void Without_a_vault_role_the_static_connection_name_or_nothing_is_used()
    {
        using (var provider = Provider(new TenantRlsOptions { Enabled = true }, new FakeRoleResolver()))
        {
            var factory = provider.GetRequiredService<TenantRlsCrossTenantDbContextFactory<ProbeContext>>();
            factory.Source.Should().Be(TenantRlsCrossTenantSource.None);
            factory.CreateDbContext().Should().BeNull();
        }

        var services = new Mock<IHisHopeDbContextFactory<ProbeContext>>();
        services.Setup(x => x.CreateDbContextForConnection("ManufacturingCrossTenantDb"))
            .Returns(() => new ProbeContext(new DbContextOptionsBuilder<ProbeContext>().UseNpgsql("Host=static").Options));
        using (var provider = Provider(new TenantRlsOptions { Enabled = true, CrossTenantConnectionName = "ManufacturingCrossTenantDb" },
                   new FakeRoleResolver(), services.Object))
        {
            var factory = provider.GetRequiredService<TenantRlsCrossTenantDbContextFactory<ProbeContext>>();
            factory.Source.Should().Be(TenantRlsCrossTenantSource.ConnectionName);
            using var db = factory.CreateDbContext()!;
            db.Database.GetConnectionString().Should().Be("Host=static");
        }
    }

    private static ServiceProvider Provider(
        TenantRlsOptions options,
        IVaultDatabaseRoleCredentialResolver resolver,
        IHisHopeDbContextFactory<ProbeContext>? serviceFactory = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ManufacturingDb"] = ServiceConnection,
            ["Vault:Database:Enabled"] = "true",
        }).Build();
        var placement = new Mock<ITenantPlacementRegistry>();
        placement.Setup(x => x.GetDefaultConnectionName("manufacturing")).Returns("ManufacturingDb");
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton(placement.Object)
            .AddSingleton<TenantPlacementConnectionResolver>()
            .AddSingleton(resolver)
            .AddSingleton(Options.Create(options));
        if (serviceFactory is not null)
            services.AddSingleton(serviceFactory);
        services.AddHisHopeTenantRlsCrossTenantDbContextFactory<ProbeContext>("manufacturing");
        return services.BuildServiceProvider();
    }

    private static VaultDatabaseConnectionStringResolver Resolver(Func<string> token, List<string> paths, bool enabled)
    {
        var tokens = new Mock<IVaultTokenProvider>();
        tokens.Setup(x => x.GetTokenAsync(It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(token()));
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient("vault")).Returns(() => new HttpClient(new StubHandler(request =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            var role = request.RequestUri.AbsolutePath.Split('/').Last();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { lease_duration = 3600, data = new { username = $"{role}-{paths.Count}", password = "leased" } })
            };
        })));
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(x => x.EnvironmentName).Returns("Production");
        return new VaultDatabaseConnectionStringResolver(
            factory.Object,
            Monitor(new VaultOptions { Address = "https://vault.test" }),
            Monitor(new VaultDatabaseOptions { Enabled = enabled, Role = "manufacturing-service-db" }),
            tokens.Object,
            environment.Object,
            NullLogger<VaultDatabaseConnectionStringResolver>.Instance);
    }

    private static IOptionsMonitor<T> Monitor<T>(T value)
    {
        var monitor = new Mock<IOptionsMonitor<T>>();
        monitor.SetupGet(x => x.CurrentValue).Returns(value);
        return monitor.Object;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    /// <summary>Fake Vault provider: every lease of a role is "cross-N" with a fresh password.</summary>
    private sealed class FakeRoleResolver : IVaultDatabaseRoleCredentialResolver
    {
        public List<string> Roles { get; } = [];
        public List<string> Invalidated { get; } = [];

        public string ResolveForRole(string configuredConnectionString, string role)
        {
            Roles.Add(role);
            return new NpgsqlConnectionStringBuilder(configuredConnectionString)
            {
                Username = "cross-1",
                Password = "cross-secret",
            }.ConnectionString;
        }

        public void InvalidateRole(string role) => Invalidated.Add(role);
    }

    public sealed class ProbeContext(DbContextOptions<ProbeContext> options) : DbContext(options);
}
