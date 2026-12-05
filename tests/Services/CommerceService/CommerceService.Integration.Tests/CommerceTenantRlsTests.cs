using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace CommerceService.Integration.Tests;

/// <summary>Shared database for <see cref="CommerceTenantRlsTests"/>: RLS enforced, two tenants seeded.</summary>
public sealed class CommerceTenantRlsFixture : IAsyncLifetime
{
    public const string TenantA = "com-rls-tenant-a";
    public const string TenantB = "com-rls-tenant-b";

    public CommerceRlsTestDatabase Database { get; private set; } = null!;
    public IReadOnlyList<TenantScopedTable> ScopedTables { get; private set; } = [];
    public Dictionary<string, CommerceRlsGraph.Ids> Ids { get; } = [];

    public async Task InitializeAsync()
    {
        Database = await CommerceRlsTestDatabase.CreateAsync("commerce_rls");
        await using (var db = Database.CreateContext(Database.OwnerConnectionString))
            ScopedTables = db.GetService<IDesignTimeModel>().Model.GetTenantScopedTables();
        foreach (var tenant in new[] { TenantA, TenantB })
            Ids[tenant] = await CommerceRlsGraph.SeedAsync(Database.Factory(Database.OwnerConnectionString), tenant);
    }

    public async Task DisposeAsync() => await Database.DisposeAsync();
}

/// <summary>
/// ADR 019 P1 leak tests for Commerce. The application connects as the table OWNER (production
/// shape), so isolation depends on FORCE ROW LEVEL SECURITY; the non-owner login is covered too.
/// Raw SQL below has no tenant filter, so the database is the only barrier being tested.
/// </summary>
public sealed class CommerceTenantRlsTests(CommerceTenantRlsFixture fixture, ITestOutputHelper output)
    : IClassFixture<CommerceTenantRlsFixture>
{
    private const string TenantA = CommerceTenantRlsFixture.TenantA;
    private const string TenantB = CommerceTenantRlsFixture.TenantB;
    private CommerceRlsTestDatabase Db => fixture.Database;

    public static TheoryData<string> Roles => new() { "owner", "app" };

    private string Connection(string role) => role == "owner" ? Db.OwnerConnectionString : Db.AppConnectionString;

    [Fact]
    public async Task Every_tenant_scoped_table_has_forced_rls_and_both_policies()
    {
        fixture.ScopedTables.Select(x => x.Table).Should().BeEquivalentTo(
            "commerce_audit_events", "commerce_buyer_addresses", "commerce_buyer_members", "commerce_buyer_organizations", "commerce_cart_lines", "commerce_carts", "commerce_complaints", "commerce_manufacturing_products", "commerce_misa_item_mappings", "commerce_misa_sync_items", "commerce_notifications",
            "commerce_order_approvals", "commerce_order_lines", "commerce_orders", "commerce_products", "commerce_profiles", "commerce_receivable_entries",
            "commerce_rfq_lines", "commerce_rfqs", "commerce_shipments");
        fixture.ScopedTables.Should().OnlyContain(table => table.TenantColumn == "TenantKey");

        var states = await ReadStatesAsync();
        foreach (var table in fixture.ScopedTables)
        {
            var state = states[table.Table];
            state.Enabled.Should().BeTrue($"{table.Table} is tenant-scoped");
            state.Forced.Should().BeTrue($"the owner must stay subject to RLS on {table.Table}");
            state.Policies.Should().Equal(["tenant_cross_read", "tenant_isolation"], $"{table.Table} needs both policies");
        }

        states["commerce_outbox_messages"].Enabled.Should().BeFalse("the outbox is declared global");
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Tenant_cannot_read_update_or_delete_another_tenants_rows_in_any_table(string role)
    {
        await using var db = Db.CreateContext(Connection(role));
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
                (await db.Database.ExecuteSqlRawAsync($"UPDATE {table.Table} SET \"TenantKey\" = \"TenantKey\" WHERE \"TenantKey\" = {{0}}", TenantB))
                    .Should().Be(0, $"{TenantA} must not update {TenantB} rows in {table.Table}");
                (await db.Database.ExecuteSqlRawAsync($"DELETE FROM {table.Table} WHERE \"TenantKey\" = {{0}}", TenantB))
                    .Should().Be(0, $"{TenantA} must not delete {TenantB} rows in {table.Table}");
#pragma warning restore EF1002
            }

            await transaction.RollbackAsync();
            await db.Database.CloseConnectionAsync();
        }

        var populated = new List<string>();
        using (HisHopeTenantScope.Begin(TenantB))
        {
            foreach (var table in fixture.ScopedTables)
            {
                if (await CountAsync(db, table.Table, TenantB) > 0)
                    populated.Add(table.Table);
            }
        }

        populated.Should().BeEquivalentTo(fixture.ScopedTables.Select(x => x.Table), "the seed writes every tenant-scoped table");
        output.WriteLine($"{role}: {populated.Count} tables held {TenantB} rows, none visible to {TenantA}");
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Writing_a_row_for_another_tenant_is_refused(string role)
    {
        using var scope = HisHopeTenantScope.Begin(TenantA);
        await using (var db = Db.CreateContext(Connection(role), integrityChecked: false))
        {
            db.Notifications.Add(new CommerceNotificationEntity
            {
                Id = Guid.NewGuid(), TenantKey = TenantB, UserId = "u", Title = "t", Message = "m", CreatedAt = DateTimeOffset.UtcNow
            });
            await AssertRlsViolationAsync(() => db.SaveChangesAsync());
        }

        await using (var db = Db.CreateContext(Connection(role)))
        {
            var orderId = fixture.Ids[TenantA].OrderId;
#pragma warning disable EF1002
            await AssertRlsViolationAsync(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE commerce_orders SET \"TenantKey\" = {0} WHERE \"Id\" = {1}", TenantB, orderId));
            await AssertRlsViolationAsync(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE commerce_order_lines SET \"TenantKey\" = {0} WHERE \"OrderId\" = {1}", TenantB, orderId));
#pragma warning restore EF1002
        }
    }

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Without_a_tenant_every_table_is_empty_and_writes_fail(string role)
    {
        HisHopeTenantScope.Current.Should().BeNull();
        await using var db = Db.CreateContext(Connection(role), integrityChecked: false);
        foreach (var table in fixture.ScopedTables)
            (await CountAsync(db, table.Table, null)).Should().Be(0, $"{table.Table} must be empty without app.tenant_key");

        db.Notifications.Add(new CommerceNotificationEntity
        {
            Id = Guid.NewGuid(), TenantKey = TenantA, UserId = "u", Title = "t", Message = "m", CreatedAt = DateTimeOffset.UtcNow
        });
        await AssertRlsViolationAsync(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Cross_tenant_role_reads_every_tenant_but_cannot_write()
    {
        await using var db = Db.CreateContext(Db.CrossTenantConnectionString, integrityChecked: false);
        (await CountAsync(db, "commerce_orders", TenantA)).Should().BeGreaterThan(0);
        (await CountAsync(db, "commerce_orders", TenantB)).Should().BeGreaterThan(0);
        await FluentActions.Awaiting(() => db.Database.ExecuteSqlRawAsync("UPDATE commerce_orders SET \"Status\" = \"Status\""))
            .Should().ThrowAsync<PostgresException>().Where(x => x.SqlState == PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task Order_and_rfq_lines_were_stamped_with_the_parent_tenant()
    {
        using var scope = HisHopeTenantScope.Begin(TenantB);
        await using var db = Db.CreateContext(Db.OwnerConnectionString);
        var ids = fixture.Ids[TenantB];
        (await db.OrderLines.Where(x => x.OrderId == ids.OrderId).Select(x => x.TenantKey).ToListAsync())
            .Should().NotBeEmpty().And.OnlyContain(x => x == TenantB);
        (await db.RfqLines.Where(x => x.RfqId == ids.RfqId).Select(x => x.TenantKey).ToListAsync())
            .Should().NotBeEmpty().And.OnlyContain(x => x == TenantB);
    }

    [Fact]
    public async Task Startup_seed_and_requests_see_only_their_tenant_through_the_persistence_layer()
    {
        var factory = Db.Factory(Db.OwnerConnectionString);
        using var scope = HisHopeTenantScope.Begin(TenantA);
        var orders = new PostgresCommerceOrderPersistence(factory);
        (await orders.GetOrderAsync(fixture.Ids[TenantB].OrderId, TenantA)).Should().BeNull();
        (await orders.GetOrdersAsync(TenantA)).Should().OnlyContain(x => x.TenantKey == TenantA).And.NotBeEmpty();
        (await new PostgresCommerceCatalogPersistence(factory).GetAllProductsAsync(TenantA))
            .Should().OnlyContain(x => x.TenantKey == TenantA).And.NotBeEmpty();
    }

    private async Task<Dictionary<string, (bool Enabled, bool Forced, string[] Policies)>> ReadStatesAsync()
    {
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
        var states = new Dictionary<string, (bool, bool, string[])>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            states[reader.GetString(0)] = (reader.GetBoolean(1), reader.GetBoolean(2), reader.IsDBNull(3) ? [] : reader.GetFieldValue<string[]>(3));
        return states;
    }

    private static async Task<int> CountAsync(CommerceDbContext db, string table, string? tenant)
    {
#pragma warning disable EF1002 // table names come from the EF model.
        return tenant is null
            ? await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table}").SingleAsync()
            : await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM {table} WHERE \"TenantKey\" = {{0}}", tenant).SingleAsync();
#pragma warning restore EF1002
    }

    internal static async Task AssertRlsViolationAsync(Func<Task> action)
    {
        var exception = await FluentActions.Awaiting(action).Should().ThrowAsync<Exception>();
        var postgres = exception.Which as PostgresException ?? exception.Which.InnerException as PostgresException;
        postgres.Should().NotBeNull("the database must refuse the write: {0}", exception.Which);
        postgres!.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        postgres.MessageText.Should().Contain("row-level security");
    }
}

/// <summary>Writes, for one tenant, a row into every tenant-scoped Commerce table through the persistence layer.</summary>
public static class CommerceRlsGraph
{
    public sealed record Ids(Guid ProductId, Guid OrderId, Guid RfqId, Guid NotificationId);

    public static async Task<Ids> SeedAsync(IDbContextFactory<CommerceDbContext> factory, string tenant)
    {
        using var scope = HisHopeTenantScope.Begin(tenant);
        var productId = Guid.NewGuid();
        await new PostgresCommerceCatalogPersistence(factory).SaveProductsAsync([new CommerceProductSnapshot(
            productId, tenant, "FX-RLS", "RLS product", "", 10m, 8m, 1, true, true, GalleryImageUrls: [])]);
        var notifications = new PostgresCommerceNotificationPersistence(factory);
        await new PostgresCommerceManufacturingSync(factory, notifications).ApplyProductChangedAsync(
            new CommerceManufacturingProductSnapshot(tenant, "FX-RLS", Guid.NewGuid(), "RLS product", "kg", true, DateTimeOffset.UtcNow));
        await new PostgresCommerceCartPersistence(factory).SaveCartAsync(
            new CommerceCartSnapshot(tenant, "buyer-rls", [new CommerceCartLineSnapshot(productId, 2)]));
        await new PostgresCommerceProfilePersistence(factory).SaveProfileAsync(
            new CommerceProfileSnapshot(tenant, "buyer-rls", "Buyer", "buyer@example.com", "", "", "standard"));
        var notificationId = Guid.NewGuid();
        await notifications.SaveNotificationAsync(
            new CommerceNotificationSnapshot(notificationId, tenant, "buyer-rls", "Hello", "World", DateTimeOffset.UtcNow, false));

        var orderId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(orderId, tenant, "buyer-rls", "pending", 20m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(productId, "FX-RLS", "RLS product", 2, 10m)]);
        await new PostgresCommerceOrderPersistence(factory).SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(
            Guid.NewGuid(), 1, order.CreatedAt, orderId, tenant, "buyer-rls", 20m,
            [new CommerceOrderLineV1(productId.ToString(), "FX-RLS", 2, 10m)]));

        var rfqId = Guid.NewGuid();
        await new PostgresCommerceRfqPersistence(factory).SaveRfqAsync(new CommerceRfqSnapshot(
            rfqId, tenant, "buyer-rls", "submitted", "quote please", null, null, DateTimeOffset.UtcNow, null,
            [new CommerceRfqLineSnapshot(productId, 5, null)]));

        var organizations = new PostgresCommerceOrganizationPersistence(factory);
        var organization = await organizations.CreateAsync(new His.Hope.CommerceService.Application.Organizations.BuyerOrganizationSnapshot(
            Guid.Empty, tenant, "KH-RLS", "RLS company", "", "pending", "standard", "prepaid", null, "VND", null, null, "", default, default));
        await organizations.UpsertMemberAsync(organization!.Id, tenant, "buyer-rls", "admin", null);
        await organizations.UpsertAddressAsync(new His.Hope.CommerceService.Application.Organizations.BuyerAddressSnapshot(
            Guid.Empty, tenant, organization.Id, "billing", "HQ", "", "", "1 RLS street", "", "", true, true));

        await using (var db = factory.CreateDbContext())
        {
            db.ReceivableEntries.Add(new CommerceReceivableEntryEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, OrganizationId = organization.Id, Kind = "adjustment", Reference = "rls-" + tenant,
                Amount = 1m, OccurredAt = DateTimeOffset.UtcNow, RecordedBy = "test", Source = "operator",
            });
            db.OrderApprovals.Add(new CommerceOrderApprovalEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, OrderId = orderId, ApproverUserId = "approver-rls",
                Decision = "approved", Comment = "", DecidedAt = DateTimeOffset.UtcNow,
            });
            db.Shipments.Add(new CommerceShipmentEntity
            {
                Id = Guid.NewGuid(), OrderId = orderId, TenantKey = tenant, State = CommerceShipmentStates.Created,
                IdempotencyKey = $"commerce-shipment:{orderId:D}", ProviderShipmentId = "SHIP-" + tenant,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            });
            db.Complaints.Add(new CommerceComplaintEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, BuyerUserId = "buyer-rls", OrderId = orderId, Category = "other",
                Message = "rls complaint " + tenant, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            db.MisaSyncItems.Add(new His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaSyncItemEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, Target = "amis", Kind = "sale", SourceKey = orderId.ToString("D"), Status = "pending",
                NextAttemptAt = DateTimeOffset.UtcNow, DocumentDate = DateTimeOffset.UtcNow, DocumentNo = "BH-" + tenant,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            db.MisaItemMappings.Add(new His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaItemMappingEntity
            {
                TenantKey = tenant, Sku = "SKU-" + tenant, ItemCode = "ITEM-" + tenant, UpdatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        return new Ids(productId, orderId, rfqId, notificationId);
    }
}
