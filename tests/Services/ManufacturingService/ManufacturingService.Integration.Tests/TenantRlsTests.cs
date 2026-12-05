using System.Diagnostics;
using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Contracts.Manufacturing;
using His.Hope.Persistence.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

/// <summary>Shared database for <see cref="TenantRlsTests"/>: RLS enforced, two tenants seeded.</summary>
public sealed class TenantRlsFixture : IAsyncLifetime
{
    public const string TenantA = "rls-tenant-a";
    public const string TenantB = "rls-tenant-b";

    public ManufacturingRlsTestDatabase Database { get; private set; } = null!;
    public IReadOnlyList<TenantScopedTable> ScopedTables { get; private set; } = [];

    public async Task InitializeAsync()
    {
        Database = await ManufacturingRlsTestDatabase.CreateAsync("manufacturing_rls");
        await using (var db = Database.CreateContext(Database.OwnerConnectionString))
            ScopedTables = db.GetService<IDesignTimeModel>().Model.GetTenantScopedTables();
        await Database.ExecuteAsOwnerAsync("""
            INSERT INTO manufacturing_uoms (id, code, name, dimension, active, created_at)
            VALUES (gen_random_uuid(), 'kg', 'Kilogram', 'Mass', true, now()) ON CONFLICT (code) DO NOTHING;
            """);
        await TenantRlsGraph.SeedAsync(Database.Factory(Database.OwnerConnectionString, audited: true), TenantA);
        await TenantRlsGraph.SeedAsync(Database.Factory(Database.OwnerConnectionString, audited: true), TenantB);
    }

    public async Task DisposeAsync() => await Database.DisposeAsync();
}

/// <summary>
/// ADR 019 P1 leak tests. The application connects as the table OWNER (the production case:
/// the runtime user is granted the owner role), so isolation depends on FORCE ROW LEVEL SECURITY;
/// the non-owner case is covered too. Statements below are raw SQL without any tenant filter so
/// the database is the only barrier being tested.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class TenantRlsTests(TenantRlsFixture fixture, ITestOutputHelper output) : IClassFixture<TenantRlsFixture>
{
    private const string TenantA = TenantRlsFixture.TenantA;
    private const string TenantB = TenantRlsFixture.TenantB;
    private ManufacturingRlsTestDatabase Db => fixture.Database;

    public static TheoryData<string> Roles => new() { "owner", "app" };

    private string Connection(string role) => role == "owner" ? Db.OwnerConnectionString : Db.AppConnectionString;

    [Fact]
    public async Task Every_tenant_scoped_table_has_forced_rls_and_both_policies()
    {
        fixture.ScopedTables.Should().HaveCount(55); // 51 + manufacturing_recall_drills and manufacturing_lot_shipments (plan 2.3) + manufacturing_tenant_settings and manufacturing_document_sequences
        fixture.ScopedTables.Should().OnlyContain(table => table.TenantColumn == "tenant_key");
        await using var connection = new NpgsqlConnection(Db.OwnerConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   array_agg(p.polname ORDER BY p.polname) FILTER (WHERE p.polname IS NOT NULL)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'public'
            LEFT JOIN pg_policy p ON p.polrelid = c.oid
            WHERE c.relkind = 'r'
            GROUP BY c.relname, c.relrowsecurity, c.relforcerowsecurity
            """, connection);
        var states = new Dictionary<string, (bool Enabled, bool Forced, string[] Policies)>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                states[reader.GetString(0)] = (reader.GetBoolean(1), reader.GetBoolean(2), reader.IsDBNull(3) ? [] : reader.GetFieldValue<string[]>(3));
        }

        foreach (var table in fixture.ScopedTables)
        {
            var state = states[table.Table];
            state.Enabled.Should().BeTrue($"{table.Table} is tenant-scoped");
            state.Forced.Should().BeTrue($"the owner must stay subject to RLS on {table.Table}");
            state.Policies.Should().Equal(["tenant_cross_read", "tenant_isolation"], $"{table.Table} needs both policies");
        }

        foreach (var global in new[] { "manufacturing_uoms", "manufacturing_uom_conversions", "manufacturing_outbox_messages", "manufacturing_event_receipts" })
            states[global].Enabled.Should().BeFalse($"{global} is declared global");
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Tenant_cannot_read_update_or_delete_another_tenants_rows_in_any_table(string role)
    {
        await using var db = Db.CreateContext(Connection(role));
        var populated = new List<string>();
        using (HisHopeTenantScope.Begin(TenantA))
        {
            await db.Database.OpenConnectionAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            foreach (var table in fixture.ScopedTables)
            {
                (await CountAsync(db, table.Table, TenantB)).Should().Be(0, $"{TenantA} must not read {TenantB} rows in {table.Table}");
                (await CountAsync(db, table.Table, null)).Should().Be(await CountAsync(db, table.Table, TenantA),
                    $"an unfiltered read of {table.Table} returns only the scoped tenant");
#pragma warning disable EF1002 // table names come from the EF model.
                (await db.Database.ExecuteSqlRawAsync($"UPDATE {table.Table} SET tenant_key = tenant_key WHERE tenant_key = {{0}}", TenantB))
                    .Should().Be(0, $"{TenantA} must not update {TenantB} rows in {table.Table}");
                (await db.Database.ExecuteSqlRawAsync($"DELETE FROM {table.Table} WHERE tenant_key = {{0}}", TenantB))
                    .Should().Be(0, $"{TenantA} must not delete {TenantB} rows in {table.Table}");
#pragma warning restore EF1002
            }

            await transaction.RollbackAsync();
            await db.Database.CloseConnectionAsync();
        }

        using (HisHopeTenantScope.Begin(TenantB))
        {
            foreach (var table in fixture.ScopedTables)
            {
                if (await CountAsync(db, table.Table, TenantB) > 0)
                    populated.Add(table.Table);
            }
        }

        populated.Should().Contain(TenantRlsGraph.ChildTables, "every child table received tenant_key from its parent");
        populated.Should().Contain(["manufacturing_lots", "manufacturing_audit_events", "manufacturing_purchase_orders", "manufacturing_production_batches"]);
        output.WriteLine($"{role}: {populated.Count} tables held {TenantB} rows, none visible to {TenantA}");
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Writing_a_row_for_another_tenant_is_refused(string role)
    {
        using var scope = HisHopeTenantScope.Begin(TenantA);
        await using (var db = Db.CreateContext(Connection(role)))
        {
            db.Machines.Add(NewMachine(TenantB, "M-FOREIGN-" + role));
            await AssertRlsViolationAsync(() => db.SaveChangesAsync());
        }

        await using (var db = Db.CreateContext(Connection(role)))
        {
            var own = await db.Machines.FirstAsync();
            own.TenantKey.Should().Be(TenantA);
#pragma warning disable EF1002
            await AssertRlsViolationAsync(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE manufacturing_machines SET tenant_key = {0} WHERE id = {1}", TenantB, own.Id));
#pragma warning restore EF1002
        }
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Without_a_tenant_every_table_is_empty_and_writes_fail(string role)
    {
        HisHopeTenantScope.Current.Should().BeNull();
        await using var db = Db.CreateContext(Connection(role));
        foreach (var table in fixture.ScopedTables)
            (await CountAsync(db, table.Table, null)).Should().Be(0, $"{table.Table} must be empty without app.tenant_key");

        db.Machines.Add(NewMachine(TenantA, "M-NO-TENANT-" + role));
        await AssertRlsViolationAsync(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        db.Machines.Add(NewMachine(string.Empty, "M-EMPTY-TENANT-" + role));
        await AssertRlsViolationAsync(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task A_setting_left_on_a_pooled_connection_does_not_reach_the_next_user()
    {
        await using (var tagged = new NpgsqlConnection(Db.OwnerConnectionString))
        {
            await tagged.OpenAsync();
            await using var set = new NpgsqlCommand("SELECT set_config('app.tenant_key', 'rls-tenant-a', false)", tagged);
            await set.ExecuteNonQueryAsync();
        }

        // Same pool, no interceptor: Npgsql resets the session (DISCARD ALL) before reuse.
        await using var next = new NpgsqlConnection(Db.OwnerConnectionString);
        await next.OpenAsync();
        await using var count = new NpgsqlCommand("SELECT count(*) FROM manufacturing_lots", next);
        ((long)(await count.ExecuteScalarAsync())!).Should().Be(0);
    }

    [Fact]
    public async Task Rls_connections_open_with_a_64_KiB_write_buffer()
    {
        new NpgsqlConnectionStringBuilder(Db.OwnerConnectionString).WriteBufferSize.Should().BeLessThan(65_536);
        using var scope = HisHopeTenantScope.Begin(TenantA);
        await using var db = Db.CreateContext(Db.OwnerConnectionString);
        await db.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        new NpgsqlConnectionStringBuilder(connection.ConnectionString).WriteBufferSize
            .Should().Be(TenantKeyConnectionInterceptor.MinimumWriteBufferSize);
        (await db.Database.SqlQueryRaw<string>("SELECT current_setting('app.tenant_key') AS \"Value\"").SingleAsync())
            .Should().Be(TenantA);
        await db.Database.CloseConnectionAsync();
    }

    [Fact]
    public async Task Cross_tenant_role_reads_every_tenant_but_cannot_write()
    {
        await using var db = Db.CreateContext(Db.CrossTenantConnectionString);
        (await CountAsync(db, "manufacturing_lots", TenantA)).Should().BeGreaterThan(0);
        (await CountAsync(db, "manufacturing_lots", TenantB)).Should().BeGreaterThan(0);
        await FluentActions.Awaiting(() => db.Database.ExecuteSqlRawAsync("UPDATE manufacturing_lots SET quantity = quantity"))
            .Should().ThrowAsync<PostgresException>().Where(x => x.SqlState == PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task Applier_turns_enforcement_off_and_on_and_repairs_a_missing_cross_tenant_policy()
    {
        await using var owner = Db.CreateContext(Db.OwnerConnectionString);
        try
        {
            var off = await TenantRlsStateApplier.ApplyAsync(owner, enforce: false, crossTenantRole: null);
            off.ChangedTables.Should().HaveCount(fixture.ScopedTables.Count);
            (await TenantRlsStateApplier.ApplyAsync(owner, enforce: false, crossTenantRole: null)).ChangedTables.Should().BeEmpty();
            (await CountAsync(owner, "manufacturing_lots", null)).Should().BeGreaterThan(0, "RLS off means the policies are inert");

            await Db.ExecuteAsOwnerAsync("DROP POLICY tenant_cross_read ON manufacturing_lots;");
            var on = await TenantRlsStateApplier.ApplyAsync(owner, enforce: true, crossTenantRole: null);
            on.ChangedTables.Should().HaveCount(fixture.ScopedTables.Count);
            on.CrossTenantPolicyCreatedTables.Should().Equal("manufacturing_lots");
            (await CountAsync(owner, "manufacturing_lots", null)).Should().Be(0);
        }
        finally
        {
            await TenantRlsStateApplier.ApplyAsync(owner, enforce: true, crossTenantRole: null);
        }
    }

    [Fact]
    public async Task Applier_refuses_to_enforce_a_scoped_table_without_its_policy()
    {
        await using var owner = Db.CreateContext(Db.OwnerConnectionString);
        await Db.ExecuteAsOwnerAsync("DROP POLICY tenant_isolation ON manufacturing_capas;");
        try
        {
            await FluentActions.Awaiting(() => TenantRlsStateApplier.ApplyAsync(owner, enforce: true, crossTenantRole: null))
                .Should().ThrowAsync<InvalidOperationException>().WithMessage("*manufacturing_capas*tenant_isolation*");
        }
        finally
        {
            await Db.ExecuteAsOwnerAsync(TenantRlsSql.EnableTenantRls("manufacturing_capas", enforcement: TenantRlsEnforcement.PoliciesOnly));
        }
    }

    [Fact]
    public async Task Suspended_data_migration_runs_across_tenants_and_restores_force()
    {
        await using var owner = Db.CreateContext(Db.OwnerConnectionString);
        await using var transaction = await owner.Database.BeginTransactionAsync();
        var updated = await owner.Database.ExecuteSqlRawAsync(TenantRlsSql.WithTenantRlsSuspended(
            ["manufacturing_lots"], "UPDATE manufacturing_lots SET quantity = quantity WHERE tenant_key IN ('rls-tenant-a', 'rls-tenant-b')"));
        updated.Should().BeGreaterThan(0);
        var forced = await owner.Database.SqlQueryRaw<bool>(
            "SELECT relforcerowsecurity AS \"Value\" FROM pg_class WHERE oid = 'manufacturing_lots'::regclass").SingleAsync();
        forced.Should().BeTrue();
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Lifecycle_automation_discovers_tenants_with_the_cross_tenant_connection_and_processes_each()
    {
        var now = DateTimeOffset.UtcNow;
        var reservationA = await SeedExpiredReservationAsync("rls-auto-a", now);
        var reservationB = await SeedExpiredReservationAsync("rls-auto-b", now);
        var automation = Automation(new TenantRlsOptions { Enabled = true, CrossTenantConnectionName = "ManufacturingCrossTenantDb" });

        var summary = await automation.RunOnceAsync(now, 100);

        summary.ExpiredReservations.Should().BeGreaterThanOrEqualTo(2);
        (await ReservationStatusAsync("rls-auto-a", reservationA)).Should().Be("Expired");
        (await ReservationStatusAsync("rls-auto-b", reservationB)).Should().Be("Expired");
    }

    [Fact]
    public async Task Lifecycle_automation_without_a_cross_tenant_connection_processes_only_fallback_tenants()
    {
        var now = DateTimeOffset.UtcNow;
        var reservationA = await SeedExpiredReservationAsync("rls-fallback-a", now);
        var reservationB = await SeedExpiredReservationAsync("rls-fallback-b", now);
        var automation = Automation(new TenantRlsOptions { Enabled = true, FallbackTenants = ["rls-fallback-a"] });

        await automation.RunOnceAsync(now, 100);

        (await ReservationStatusAsync("rls-fallback-a", reservationA)).Should().Be("Expired");
        (await ReservationStatusAsync("rls-fallback-b", reservationB)).Should().Be("Reserved",
            "with RLS enforced the job cannot see tenants it was not told about");
    }

    [Fact]
    public async Task Lifecycle_automation_discovers_tenants_through_the_vault_cross_tenant_role()
    {
        var now = DateTimeOffset.UtcNow;
        var reservationA = await SeedExpiredReservationAsync("rls-vault-a", now);
        var reservationB = await SeedExpiredReservationAsync("rls-vault-b", now);
        var vault = new CrossTenantVaultFake(Db.CrossTenantConnectionString);
        var options = new TenantRlsOptions
        {
            Enabled = true,
            CrossTenantVaultRole = "manufacturing_rls-cross-tenant",
            CrossTenantConnectionName = "does-not-exist",
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            // The service connection (owner login); the fake Vault swaps in the cross-tenant login.
            ["ConnectionStrings:ManufacturingDb"] = Db.OwnerConnectionString,
            ["Vault:Database:Enabled"] = "true",
        }).Build();
        var registry = new TenantPlacementRegistry(
            Options.Create(new TenantPlacementOptions
            {
                Services = { ["manufacturing"] = new TenantPlacementServiceOptions { DefaultConnectionName = "ManufacturingDb" } },
            }),
            new RlsTestHostEnvironment(),
            NullLogger<TenantPlacementRegistry>.Instance);
        await using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<ITenantPlacementRegistry>(registry)
            .AddSingleton<TenantPlacementConnectionResolver>()
            .AddSingleton<His.Hope.Secrets.IVaultDatabaseRoleCredentialResolver>(vault)
            .AddSingleton(Options.Create(options))
            .AddHisHopeTenantRlsCrossTenantDbContextFactory<ManufacturingDbContext>(
                "manufacturing", npgsql => npgsql.MigrationsAssembly(typeof(ManufacturingDbContext).Assembly.GetName().Name))
            .BuildServiceProvider();
        var automation = new ManufacturingLifecycleAutomation(
            new RoutingFactory(Db), Options.Create(options), registry, NullLogger<ManufacturingLifecycleAutomation>.Instance,
            provider.GetRequiredService<TenantRlsCrossTenantDbContextFactory<ManufacturingDbContext>>());

        var summary = await automation.RunOnceAsync(now, 100);

        vault.Roles.Should().NotBeEmpty().And.OnlyContain(role => role == "manufacturing_rls-cross-tenant");
        summary.ExpiredReservations.Should().BeGreaterThanOrEqualTo(2);
        (await ReservationStatusAsync("rls-vault-a", reservationA)).Should().Be("Expired");
        (await ReservationStatusAsync("rls-vault-b", reservationB)).Should().Be("Expired");
    }

    [RlsBenchmarkFact]
    public async Task Benchmark_list_query_with_rls_on_and_off()
    {
        const string tenant = "rls-bench";
        const int rows = 10_000;
        await Db.ExecuteAsOwnerAsync($"""
            ALTER TABLE manufacturing_lots NO FORCE ROW LEVEL SECURITY;
            INSERT INTO manufacturing_lots (id, tenant_key, sku, quantity, uom, disposition, lot_code, lot_type, quality_status, created_by, created_at)
            SELECT gen_random_uuid(), t.tenant, 'RM-BENCH-' || (g % 20), 10, 'kg', 'Released', t.tenant || '-LOT-' || g, 'RawMaterial', 'Passed', 'bench', now()
            FROM generate_series(1, {rows}) g CROSS JOIN (VALUES ('{tenant}'), ('rls-bench-other')) AS t(tenant)
            ON CONFLICT DO NOTHING;
            ALTER TABLE manufacturing_lots FORCE ROW LEVEL SECURITY;
            ANALYZE manufacturing_lots;
            """);

        // A 64 KiB write buffer keeps GetAvailability's ~8 KiB id-array query in one socket write.
        // With the default 8 KiB buffer, ANY extra round trip before that query (set_config, or
        // even a plain SELECT 1) showed a ~44 ms stall on Docker Desktop: a TCP delayed-ACK artifact
        // of split writes, not an RLS cost. Since ADR 019 P2 the interceptor raises the buffer to
        // 64 KiB itself, so the "8 KiB configured" interceptor rows run with 64 KiB as well; the
        // no-interceptor row of that block is the plain 8 KiB baseline.
        var largeBuffer = new NpgsqlConnectionStringBuilder(Db.OwnerConnectionString) { WriteBufferSize = 65_536 }.ConnectionString;
        IDbContextFactory<ManufacturingDbContext> Plain(string connection) =>
            new OptionsFactory(new DbContextOptionsBuilder<ManufacturingDbContext>().UseNpgsql(connection).Options);

        await using var owner = Db.CreateContext(Db.OwnerConnectionString);
        try
        {
            output.WriteLine($"rows: {rows} lots for {tenant} + {rows} for another tenant; 300 iterations after 30 warm-up");
            output.WriteLine("list = GetLotsAsync page of 50; availability = GetAvailability (3 queries, 500-id array)");
            foreach (var (label, connection) in new[] { ("8 KiB configured   ", Db.OwnerConnectionString), ("64 KiB configured  ", largeBuffer) })
            {
                await TenantRlsStateApplier.ApplyAsync(owner, enforce: false, crossTenantRole: null);
                var baseline = await MeasureAsync(new PostgresManufacturingStore(Plain(connection)), tenant);
                var interceptorOnly = await MeasureAsync(new PostgresManufacturingStore(Db.Factory(connection)), tenant);
                await TenantRlsStateApplier.ApplyAsync(owner, enforce: true, crossTenantRole: null);
                var enforced = await MeasureAsync(new PostgresManufacturingStore(Db.Factory(connection)), tenant);
                output.WriteLine($"{label} | no interceptor, RLS off : {baseline}");
                output.WriteLine($"{label} | interceptor,    RLS off : {interceptorOnly}");
                output.WriteLine($"{label} | interceptor,    RLS on  : {enforced}");
            }
        }
        finally
        {
            await TenantRlsStateApplier.ApplyAsync(owner, enforce: true, crossTenantRole: null);
            await Db.ExecuteAsOwnerAsync($"""
                ALTER TABLE manufacturing_lots NO FORCE ROW LEVEL SECURITY;
                DELETE FROM manufacturing_lots WHERE tenant_key IN ('{tenant}', 'rls-bench-other');
                ALTER TABLE manufacturing_lots FORCE ROW LEVEL SECURITY;
                """);
        }
    }

    private static async Task<string> MeasureAsync(PostgresManufacturingStore store, string tenant)
    {
        const int iterations = 300;
        var page = new List<double>(iterations);
        var availability = new List<double>(iterations);
        using var scope = HisHopeTenantScope.Begin(tenant);
        for (var i = 0; i < 30; i++)
        {
            await store.GetLotsAsync(tenant, null, null, 50);
            store.GetAvailability(tenant, "RM-BENCH-1");
        }

        for (var i = 0; i < iterations; i++)
        {
            var watch = Stopwatch.StartNew();
            (await store.GetLotsAsync(tenant, null, null, 50)).Should().HaveCount(50);
            page.Add(watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            store.GetAvailability(tenant, "RM-BENCH-1").ReleasedQuantity.Should().BeGreaterThan(0);
            availability.Add(watch.Elapsed.TotalMilliseconds);
        }

        static double P(List<double> values, double q) => values.Order().ElementAt((int)Math.Ceiling(q * values.Count) - 1);
        return $"list p50 {P(page, 0.5):F2} p95 {P(page, 0.95):F2} ms | availability p50 {P(availability, 0.5):F2} p95 {P(availability, 0.95):F2} ms";
    }

    private ManufacturingLifecycleAutomation Automation(TenantRlsOptions options) =>
        new(new RoutingFactory(Db), Options.Create(options), null, NullLogger<ManufacturingLifecycleAutomation>.Instance);

    private async Task<Guid> SeedExpiredReservationAsync(string tenant, DateTimeOffset now)
    {
        using var scope = HisHopeTenantScope.Begin(tenant);
        var lotId = Guid.NewGuid();
        var reservationId = Guid.NewGuid();
        await using var db = Db.CreateContext(Db.OwnerConnectionString, audited: true);
        db.Lots.Add(new ManufacturingLotEntity { Id = lotId, TenantKey = tenant, Sku = "RM-AUTO", Quantity = 10, Uom = "kg", Disposition = "Released", LotCode = $"LOT-{tenant}-{lotId:N}", LotType = "RawMaterial", QualityStatus = "Passed", CreatedAt = now });
        db.LotReservations.Add(new ManufacturingLotReservationEntity { Id = reservationId, TenantKey = tenant, LotId = lotId, ReferenceType = "SalesOrder", ReferenceId = Guid.NewGuid(), Quantity = 1, Uom = "kg", Status = "Reserved", CreatedAt = now.AddHours(-1), ExpiresAt = now.AddMinutes(-1) });
        await db.SaveChangesAsync();
        return reservationId;
    }

    private async Task<string> ReservationStatusAsync(string tenant, Guid reservationId)
    {
        using var scope = HisHopeTenantScope.Begin(tenant);
        await using var db = Db.CreateContext(Db.OwnerConnectionString);
        return await db.LotReservations.Where(x => x.Id == reservationId).Select(x => x.Status).SingleAsync();
    }

    private static ManufacturingMachineEntity NewMachine(string tenant, string code) => new()
    {
        Id = Guid.NewGuid(), TenantKey = tenant, Code = code, Name = code, Status = "Available", Active = true,
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static async Task<int> CountAsync(ManufacturingDbContext db, string table, string? tenant)
    {
#pragma warning disable EF1002 // table names come from the EF model.
        return tenant is null
            ? await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table}").SingleAsync()
            : await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table} WHERE tenant_key = {{0}}", tenant).SingleAsync();
#pragma warning restore EF1002
    }

    private static async Task AssertRlsViolationAsync(Func<Task> action)
    {
        var exception = await FluentActions.Awaiting(action).Should().ThrowAsync<Exception>();
        var postgres = exception.Which as PostgresException ?? exception.Which.InnerException as PostgresException;
        postgres.Should().NotBeNull("the database must refuse the write: {0}", exception.Which);
        postgres!.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        postgres.MessageText.Should().Contain("row-level security");
    }

    /// <summary>Routes the service connection to the owner login and the cross-tenant name to the group login.</summary>
    private sealed class RoutingFactory(ManufacturingRlsTestDatabase db) : IHisHopeDbContextFactory<ManufacturingDbContext>
    {
        public ManufacturingDbContext CreateDbContext(string? tenantKey = null) => db.CreateContext(db.OwnerConnectionString, audited: true);
        public Task<ManufacturingDbContext> CreateDbContextAsync(string? tenantKey = null, CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext(tenantKey));
        public ManufacturingDbContext CreateDbContextForConnection(string connectionName) =>
            connectionName == "ManufacturingCrossTenantDb"
                ? db.CreateContext(db.CrossTenantConnectionString)
                : db.CreateContext(db.OwnerConnectionString, audited: true);
        public Task<ManufacturingDbContext> CreateDbContextForConnectionAsync(string connectionName, CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContextForConnection(connectionName));
        public IReadOnlyList<string> GetRegisteredConnectionNames() => ["ManufacturingDb"];
    }

    private sealed class RlsTestHostEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "ManufacturingService.Integration.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class OptionsFactory(DbContextOptions<ManufacturingDbContext> options) : IDbContextFactory<ManufacturingDbContext>
    {
        public ManufacturingDbContext CreateDbContext() => new(options);
    }
}

/// <summary>Fake Vault provider: leases of any role are the test database's cross-tenant login.</summary>
internal sealed class CrossTenantVaultFake(string crossTenantConnectionString) : His.Hope.Secrets.IVaultDatabaseRoleCredentialResolver
{
    private readonly NpgsqlConnectionStringBuilder _login = new(crossTenantConnectionString);

    public List<string> Roles { get; } = [];

    public string ResolveForRole(string configuredConnectionString, string role)
    {
        lock (Roles)
            Roles.Add(role);
        return new NpgsqlConnectionStringBuilder(configuredConnectionString)
        {
            Username = _login.Username,
            Password = _login.Password,
        }.ConnectionString;
    }

    public void InvalidateRole(string role)
    {
    }
}

/// <summary>Runs only with MANUFACTURING_RLS_BENCHMARK=1 (slow, prints timings).</summary>
public sealed class RlsBenchmarkFactAttribute : FactAttribute
{
    public RlsBenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("MANUFACTURING_RLS_BENCHMARK") != "1")
            Skip = "Set MANUFACTURING_RLS_BENCHMARK=1 to run the RLS latency benchmark.";
    }
}

/// <summary>Creates, for one tenant, rows in the parent tables and all six child tables through the stores.</summary>
internal static class TenantRlsGraph
{
    public static readonly string[] ChildTables =
    [
        "manufacturing_transformation_inputs", "manufacturing_recipe_components", "manufacturing_quality_test_results",
        "manufacturing_purchase_order_lines", "manufacturing_operation_executions", "manufacturing_production_batch_inputs",
    ];

    public static async Task SeedAsync(IDbContextFactory<ManufacturingDbContext> factory, string tenant)
    {
        using var scope = HisHopeTenantScope.Begin(tenant);
        var store = new PostgresManufacturingStore(factory);
        var lot = await store.CreateLotAsync(new CreateLotRequest(tenant, "RM-RLS", 100, "kg"));
        await store.CreateMachineAsync(new CreateMachineRequest(tenant, "M-RLS", "RLS machine"));

        var transformation = await store.CreateTransformationAsync(new CreateTransformationRequest(
            tenant, "WIP-RLS", 5, "kg", [new TransformationInput(lot.Id, 10)]));
        transformation.Error.Should().BeNull();

        var recipe = store.CreateRecipe(new CreateRecipeRequest(
            tenant, "FG-RLS", 1, "drying", "kg", 80, [new RecipeComponentRequest("RM-RLS", 2, "kg")]));

        var inspection = await store.CreateQualityInspectionAsync(new CreateQualityInspectionRequest(
            lot.Id, tenant, "Pass", 10, "qa", Results: [new QualityTestResultRequest("MOIST", "Moisture", 10, "%", "Pass", 0, 12)]));
        inspection.Error.Should().BeNull();

        var supplierId = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            db.Suppliers.Add(new ManufacturingSupplierEntity
            {
                Id = supplierId, TenantKey = tenant, Code = "SUP-RLS", Name = "RLS supplier", Active = true,
                ApprovalStatus = "Approved", RiskLevel = "Low", CreatedAt = DateTimeOffset.UtcNow
            });
            db.Materials.Add(new ManufacturingMaterialEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, Sku = "RM-RLS", Name = "RLS material", BaseUomCode = "kg",
                Active = true, CreatedAt = DateTimeOffset.UtcNow
            });
            db.SupplierMaterialApprovals.Add(new ManufacturingSupplierMaterialApprovalEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, SupplierId = supplierId, MaterialSku = "RM-RLS", ApprovedUom = "kg",
                EffectiveFrom = DateTimeOffset.UtcNow.AddDays(-1), Status = "Approved", CreatedAt = DateTimeOffset.UtcNow, CreatedBy = "system"
            });
            await db.SaveChangesAsync();
        }

        var purchaseOrder = new ManufacturingProcurementStore(factory).CreatePurchaseOrder(new CreatePurchaseOrderRequest(
            tenant, supplierId, "PO-RLS-001", "VND", [new PurchaseOrderLineRequest("RM-RLS", 10, "kg", 1000)]));
        purchaseOrder.Error.Should().BeNull();

        var production = new ManufacturingProductionStore(factory);
        var order = await production.CreateOrderAsync(tenant, new CreateProductionOrderRequest("MO-RLS-001", "FG-RLS", recipe.Id, 40, "kg"));
        order.Error.Should().BeNull();
        (await production.ReleaseOrderAsync(tenant, order.Order!.Id)).Error.Should().BeNull();
        var reservation = await new ManufacturingReservationStore(factory).ReserveAsync(
            tenant, lot.Id, new CreateLotReservationRequest("ProductionOrder", order.Order.Id, 50));
        reservation.Error.Should().BeNull();
        var batch = await production.CreateBatchAsync(tenant, new CreateProductionBatchRequest(
            order.Order.Id, "BATCH-RLS-001", 40, null, [new ProductionInputRequest(lot.Id, reservation.Reservation!.Id, 50)]));
        batch.Error.Should().BeNull();
        (await production.ChangeBatchStatusAsync(tenant, batch.Batch!.Id, "Started")).Error.Should().BeNull();
        (await production.RecordOperationAsync(tenant, batch.Batch.Id, new RecordOperationRequest(1, "drying", "operator", 50, 40, true, "Pass")))
            .Error.Should().BeNull();
    }
}
