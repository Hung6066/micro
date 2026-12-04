using His.Hope.ContentService.Infrastructure;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ContentService.Integration.Tests;

/// <summary>
/// Connection used by the Content HTTP suites. CONTENT_TEST_TENANT_RLS=1 runs them with
/// TenantRls:Enabled=true against a database the service OWNS as a non-superuser (production
/// shape), so startup enforces RLS and every request goes through the database barrier.
/// </summary>
public static class ContentTestDatabase
{
    private static readonly Lazy<string> RlsConnection = new(() =>
        ContentRlsTestDatabase.CreateAsync("content_http_rls", enforce: false).GetAwaiter().GetResult().OwnerConnectionString);

    public static bool TenantRlsEnabled => Environment.GetEnvironmentVariable("CONTENT_TEST_TENANT_RLS") == "1";

    /// <summary>Superuser connection of the test server (DATABASE_CONTENT_URL or the local default).</summary>
    public static string AdminConnectionString =>
        Environment.GetEnvironmentVariable("CONTENT_TEST_POSTGRES_CONNECTION")
        ?? Environment.GetEnvironmentVariable("DATABASE_CONTENT_URL")
        ?? "Host=localhost;Port=5433;Database=contentdb;Username=postgres;Password=postgres";

    public static string ConnectionString => TenantRlsEnabled
        ? RlsConnection.Value
        : Environment.GetEnvironmentVariable("DATABASE_CONTENT_URL")
          ?? "Host=localhost;Port=5433;Database=contentdb;Username=postgres;Password=postgres";
}

/// <summary>
/// A Content database prepared like production for ADR 019 tests: the application logs in as a
/// non-superuser that OWNS the tables (production: Vault dynamic user with <c>SET ROLE osown_…</c>),
/// so only FORCE ROW LEVEL SECURITY keeps it subject to RLS. A second, non-owner login has DML
/// grants, and a <c>&lt;db&gt;_cross_tenant</c> group with a read-only login exists before
/// migrations run so <c>tenant_cross_read</c> is created. The roles and database are created with
/// the test server's superuser (<see cref="ContentTestDatabase.AdminConnectionString"/>).
/// </summary>
public sealed class ContentRlsTestDatabase
{
    public const string OwnerRole = "cnt_rls_owner";
    public const string AppRole = "cnt_rls_app";
    public const string CrossLoginRole = "cnt_rls_cross";
    private const string Password = "rls-test-pass";

    private ContentRlsTestDatabase(string owner, string app, string cross)
    {
        OwnerConnectionString = owner;
        AppConnectionString = app;
        CrossTenantConnectionString = cross;
    }

    public string OwnerConnectionString { get; }
    public string AppConnectionString { get; }
    public string CrossTenantConnectionString { get; }

    public static async Task<ContentRlsTestDatabase> CreateAsync(string database, bool enforce = true)
    {
        // Roles and databases are created from the maintenance database, so the configured test
        // database does not have to exist yet.
        var admin = new NpgsqlConnectionStringBuilder(ContentTestDatabase.AdminConnectionString) { Database = "postgres" }.ConnectionString;
        var crossGroup = database + "_cross_tenant";
        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection, $"""
                DO $roles$
                BEGIN
                    -- Suites create these shared roles in parallel; serialize the check-then-create
                    -- (otherwise: 23505 on pg_authid_rolname_index).
                    PERFORM pg_advisory_xact_lock(hashtext('content-rls-test-roles'));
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

        var result = new ContentRlsTestDatabase(For(OwnerRole), For(AppRole), For(CrossLoginRole));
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

    public DbContextOptions<ContentDbContext> Options(string connectionString, bool integrityChecked = true)
    {
        var builder = new DbContextOptionsBuilder<ContentDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(ContentDbContext).Assembly.GetName().Name))
            .UseHisHopeTenantRls(new TenantKeyConnectionInterceptor());
        if (integrityChecked)
            builder.AddInterceptors(new ContentTenantIntegrityInterceptor(new HttpContextAccessor()));
        return builder.Options;
    }

    public ContentDbContext CreateContext(string connectionString, bool integrityChecked = true) =>
        new(Options(connectionString, integrityChecked));

    public IDbContextFactory<ContentDbContext> Factory(string connectionString) =>
        new RlsDbContextFactory(Options(connectionString));

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class RlsDbContextFactory(DbContextOptions<ContentDbContext> options) : IDbContextFactory<ContentDbContext>
    {
        public ContentDbContext CreateDbContext() => new(options);
    }
}
