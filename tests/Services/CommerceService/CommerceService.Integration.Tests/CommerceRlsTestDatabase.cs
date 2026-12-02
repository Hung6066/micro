using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CommerceService.Integration.Tests;

/// <summary>
/// A Commerce database prepared like production for ADR 019 tests: the application logs in as a
/// non-superuser that OWNS the tables (production: Vault dynamic user with <c>SET ROLE osown_…</c>),
/// so only FORCE ROW LEVEL SECURITY keeps it subject to RLS. A second, non-owner login has DML
/// grants, and a <c>&lt;db&gt;_cross_tenant</c> group with a read-only login exists before
/// migrations run so <c>tenant_cross_read</c> is created.
/// </summary>
/// <remarks>Superusers bypass RLS even with FORCE, so the container superuser is used only to
/// create roles and the database.</remarks>
public sealed class CommerceRlsTestDatabase : IAsyncDisposable
{
    public const string OwnerRole = "com_rls_owner";
    public const string AppRole = "com_rls_app";
    public const string CrossLoginRole = "com_rls_cross";
    private const string Password = "rls-test-pass";

    private readonly PostgreSqlContainer? _container;

    private CommerceRlsTestDatabase(PostgreSqlContainer? container, string database, string owner, string app, string cross)
    {
        _container = container;
        Database = database;
        OwnerConnectionString = owner;
        AppConnectionString = app;
        CrossTenantConnectionString = cross;
    }

    public string Database { get; }
    public string OwnerConnectionString { get; }
    public string AppConnectionString { get; }
    public string CrossTenantConnectionString { get; }

    public static async Task<CommerceRlsTestDatabase> CreateAsync(string database, bool enforce = true)
    {
        PostgreSqlContainer? container = null;
        var admin = Environment.GetEnvironmentVariable("COMMERCE_TEST_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(admin))
        {
            container = new PostgreSqlBuilder()
                .WithImage("postgres:16-alpine")
                .WithDatabase("postgres_admin")
                .WithUsername("testuser")
                .WithPassword("testpass123!")
                .WithCleanUp(true)
                .Build();
            await container.StartAsync();
            admin = container.GetConnectionString();
        }

        var crossGroup = database + "_cross_tenant";
        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"""
                DO $roles$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{OwnerRole}') THEN
                        CREATE ROLE {OwnerRole} LOGIN PASSWORD '{Password}' NOSUPERUSER NOBYPASSRLS NOCREATEROLE;
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{AppRole}') THEN
                        CREATE ROLE {AppRole} LOGIN PASSWORD '{Password}' NOSUPERUSER NOBYPASSRLS NOCREATEROLE;
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{crossGroup}') THEN
                        CREATE ROLE {crossGroup} NOLOGIN NOBYPASSRLS;
                    END IF;
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{CrossLoginRole}') THEN
                        CREATE ROLE {CrossLoginRole} LOGIN PASSWORD '{Password}' NOSUPERUSER NOBYPASSRLS NOCREATEROLE;
                    END IF;
                END
                $roles$;
                GRANT {crossGroup} TO {CrossLoginRole};
                """);
            await ExecuteAsync(connection, $"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
            await ExecuteAsync(connection, $"CREATE DATABASE {database} OWNER {OwnerRole}");
        }

        var builder = new NpgsqlConnectionStringBuilder(admin) { Database = database, Pooling = true };
        string For(string role) =>
            new NpgsqlConnectionStringBuilder(builder.ConnectionString) { Username = role, Password = Password }.ConnectionString;

        var result = new CommerceRlsTestDatabase(container, database, For(OwnerRole), For(AppRole), For(CrossLoginRole));
        await using (var db = result.CreateContext(result.OwnerConnectionString))
        {
            await db.Database.MigrateAsync();
            if (enforce)
                await TenantRlsStateApplier.ApplyAsync(db, enforce: true, crossTenantRole: null);
        }

        await using (var connection = new NpgsqlConnection(result.OwnerConnectionString))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"""
                GRANT USAGE ON SCHEMA public TO {AppRole}, {crossGroup};
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {AppRole};
                GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {AppRole};
                GRANT SELECT ON ALL TABLES IN SCHEMA public TO {crossGroup};
                """);
        }

        return result;
    }

    public DbContextOptions<CommerceDbContext> Options(string connectionString, bool integrityChecked = true)
    {
        var builder = new DbContextOptionsBuilder<CommerceDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(CommerceDbContext).Assembly.GetName().Name))
            .UseHisHopeTenantRls(new TenantKeyConnectionInterceptor());
        if (integrityChecked)
            builder.AddInterceptors(new CommerceTenantIntegrityInterceptor(new HttpContextAccessor()));
        return builder.Options;
    }

    public CommerceDbContext CreateContext(string connectionString, bool integrityChecked = true) =>
        new(Options(connectionString, integrityChecked));

    public IDbContextFactory<CommerceDbContext> Factory(string connectionString) =>
        new RlsDbContextFactory(Options(connectionString));

    public async Task ExecuteAsOwnerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(OwnerConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, sql);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_container is not null)
            await _container.DisposeAsync();
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class RlsDbContextFactory(DbContextOptions<CommerceDbContext> options) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(options);
    }
}
