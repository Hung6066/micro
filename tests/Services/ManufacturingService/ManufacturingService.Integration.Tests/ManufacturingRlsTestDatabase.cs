using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

/// <summary>
/// A Manufacturing database prepared like production for ADR 019 tests: the application logs
/// in as a non-superuser that OWNS the tables (production: Vault dynamic user with
/// <c>SET ROLE osown_…</c>), so only FORCE ROW LEVEL SECURITY keeps it subject to RLS. A second,
/// non-owner login has DML grants, and a <c>&lt;db&gt;_cross_tenant</c> group with a read-only login
/// exists before migrations run so <c>tenant_cross_read</c> is created.
/// </summary>
/// <remarks>Superusers bypass RLS even with FORCE, so the container superuser is used only to
/// create roles and the database.</remarks>
public sealed class ManufacturingRlsTestDatabase : IAsyncDisposable
{
    public const string OwnerRole = "mfg_rls_owner";
    public const string AppRole = "mfg_rls_app";
    public const string CrossLoginRole = "mfg_rls_cross";
    private const string Password = "rls-test-pass";

    private readonly PostgreSqlContainer? _container;

    private ManufacturingRlsTestDatabase(PostgreSqlContainer? container, string database, string ownerConnection, string appConnection, string crossConnection)
    {
        _container = container;
        Database = database;
        OwnerConnectionString = ownerConnection;
        AppConnectionString = appConnection;
        CrossTenantConnectionString = crossConnection;
    }

    public string Database { get; }
    public string CrossTenantGroupRole => Database + "_cross_tenant";
    public string OwnerConnectionString { get; }
    public string AppConnectionString { get; }
    public string CrossTenantConnectionString { get; }

    /// <summary>
    /// Creates the roles and a database owned by <see cref="OwnerRole"/>, migrates it as the owner
    /// (through the RLS interceptor, like the service) and, when <paramref name="enforce"/> is
    /// true, enables and forces RLS with <see cref="TenantRlsStateApplier"/>.
    /// </summary>
    public static async Task<ManufacturingRlsTestDatabase> CreateAsync(string database, bool enforce = true)
    {
        PostgreSqlContainer? container = null;
        var admin = Environment.GetEnvironmentVariable("MANUFACTURING_TEST_POSTGRES_CONNECTION");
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
        string For(string role)
        {
            var roleBuilder = new NpgsqlConnectionStringBuilder(builder.ConnectionString) { Username = role, Password = Password };
            return roleBuilder.ConnectionString;
        }

        var result = new ManufacturingRlsTestDatabase(container, database, For(OwnerRole), For(AppRole), For(CrossLoginRole));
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

    public DbContextOptions<ManufacturingDbContext> Options(string connectionString, bool audited = false)
    {
        var builder = new DbContextOptionsBuilder<ManufacturingDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(ManufacturingDbContext).Assembly.GetName().Name))
            .UseHisHopeTenantRls(new TenantKeyConnectionInterceptor());
        if (audited)
            builder.AddInterceptors(new ManufacturingAuditSaveChangesInterceptor(new HttpContextAccessor()));
        return builder.Options;
    }

    public ManufacturingDbContext CreateContext(string connectionString, bool audited = false) =>
        new(Options(connectionString, audited));

    public IDbContextFactory<ManufacturingDbContext> Factory(string connectionString, bool audited = false) =>
        new RlsDbContextFactory(Options(connectionString, audited));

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

    private sealed class RlsDbContextFactory(DbContextOptions<ManufacturingDbContext> options) : IDbContextFactory<ManufacturingDbContext>
    {
        public ManufacturingDbContext CreateDbContext() => new(options);
    }
}
