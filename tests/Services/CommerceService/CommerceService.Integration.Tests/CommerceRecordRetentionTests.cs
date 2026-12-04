using System.Text.Json;
using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using His.Hope.Persistence.Tenancy;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

/// <summary>
/// Plan 2.8 for Commerce: deletes of business records are soft, legal records cannot be deleted, and the
/// retention purge removes only rows soft-deleted longer ago than the retention period. Also plan 2.3:
/// moving an order to "shipped" writes Commerce.OrderShipped.v1 in the same transaction.
/// </summary>
public sealed class CommerceRecordRetentionTests : IAsyncLifetime
{
    private const string Tenant = "tenant-ret";
    private const string OtherTenant = "tenant-ret-b";
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commerceretention").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();

    private Factory factory = null!;
    private PostgresCommerceOrderPersistence orders = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new Factory(container.GetConnectionString());
        await using (var db = factory.CreateDbContext()) await db.Database.MigrateAsync();
        orders = new PostgresCommerceOrderPersistence(factory);
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    [Fact]
    public async Task Deleting_an_order_soft_deletes_it_and_deleting_a_ledger_or_audit_row_is_refused()
    {
        var orderId = await PlaceAsync(Tenant);
        await using (var db = factory.CreateDbContext())
        {
            var order = await db.Orders.Include(x => x.Lines).SingleAsync(x => x.Id == orderId);
            db.Orders.Remove(order);
            await db.SaveChangesAsync();
        }

        await using (var db = factory.CreateDbContext())
        {
            (await db.Orders.AnyAsync(x => x.Id == orderId)).Should().BeFalse("the query filter hides soft-deleted orders");
            var stored = await db.Orders.IgnoreQueryFilters().SingleAsync(x => x.Id == orderId);
            db.Entry(stored).Property<bool>("IsDeleted").CurrentValue.Should().BeTrue();
            db.Entry(stored).Property<DateTimeOffset?>("DeletedAt").CurrentValue.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
            db.Entry(stored).Property<string?>("DeletedBy").CurrentValue.Should().Be("system");
            (await db.OrderLines.IgnoreQueryFilters().CountAsync(x => x.OrderId == orderId && EF.Property<bool>(x, "IsDeleted")))
                .Should().Be(1, "the cascade soft-deletes the loaded lines too");
        }

        await using (var db = factory.CreateDbContext())
        {
            db.ReceivableEntries.Add(new CommerceReceivableEntryEntity
            {
                Id = Guid.NewGuid(), TenantKey = Tenant, OrganizationId = Guid.NewGuid(), Kind = CommerceReceivableKinds.Payment,
                Reference = "BANK-1", Amount = -10, OccurredAt = DateTimeOffset.UtcNow, RecordedBy = "test",
            });
            await db.SaveChangesAsync();
        }

        await using (var db = factory.CreateDbContext())
        {
            db.ReceivableEntries.Remove(await db.ReceivableEntries.FirstAsync(x => x.TenantKey == Tenant));
            var act = () => db.SaveChangesAsync();
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("commerce_legal_record_delete_refused:*");
        }
        (await CountAsync(db => db.ReceivableEntries.CountAsync(x => x.TenantKey == Tenant))).Should().Be(1);
    }

    [Fact]
    public async Task Purge_removes_only_rows_soft_deleted_before_the_retention_period_and_keeps_invoiced_orders()
    {
        var now = DateTimeOffset.UtcNow;
        var old = now.AddYears(-8);
        var recent = now.AddYears(-6);

        var oldOrder = await PlaceAsync(Tenant);
        var recentOrder = await PlaceAsync(Tenant);
        var liveOrder = await PlaceAsync(Tenant);
        var invoicedOrder = await PlaceAsync(Tenant);
        var otherTenantOrder = await PlaceAsync(OtherTenant);
        var keptOrderWithOldLine = await PlaceAsync(Tenant, lines: 2);
        var oldRfq = await AddRfqAsync(Tenant);
        var oldOrganization = await AddOrganizationAsync(Tenant);
        var organizationWithLedger = await AddOrganizationAsync(Tenant);

        await using (var db = factory.CreateDbContext())
        {
            db.ReceivableEntries.AddRange(
                new CommerceReceivableEntryEntity
                {
                    Id = Guid.NewGuid(), TenantKey = Tenant, OrganizationId = Guid.NewGuid(), Kind = CommerceReceivableKinds.Invoice, OrderId = invoicedOrder,
                    Reference = "INV-1", Amount = 10, OccurredAt = old, RecordedBy = "system",
                },
                new CommerceReceivableEntryEntity
                {
                    Id = Guid.NewGuid(), TenantKey = Tenant, OrganizationId = organizationWithLedger, Kind = CommerceReceivableKinds.Adjustment,
                    Reference = "OPEN-1", Amount = 5, OccurredAt = old, RecordedBy = "system", Source = "operator",
                });
            db.OrderApprovals.Add(new CommerceOrderApprovalEntity
            {
                Id = Guid.NewGuid(), TenantKey = Tenant, OrderId = oldOrder, ApproverUserId = "approver", Decision = "approved", DecidedAt = old,
            });
            await db.SaveChangesAsync();

            // Soft delete through EF (the interceptor), then age the deletions.
            db.Orders.RemoveRange(await db.Orders.Where(x => new[] { oldOrder, recentOrder, invoicedOrder, otherTenantOrder }.Contains(x.Id)).ToListAsync());
            db.OrderLines.Remove(await db.OrderLines.Where(x => x.OrderId == keptOrderWithOldLine).OrderBy(x => x.Id).FirstAsync());
            db.Rfqs.Remove(await db.Rfqs.SingleAsync(x => x.Id == oldRfq));
            db.BuyerOrganizations.RemoveRange(await db.BuyerOrganizations.Where(x => x.Id == oldOrganization || x.Id == organizationWithLedger).ToListAsync());
            await db.SaveChangesAsync();
            await SetDeletedAtAsync(db, "commerce_orders", recent, recentOrder);
            await SetDeletedAtAsync(db, "commerce_orders", old, oldOrder, invoicedOrder, otherTenantOrder);
            await db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE commerce_order_lines SET "DeletedAt" = {old} WHERE "OrderId" = {keptOrderWithOldLine} AND "IsDeleted" """);
            await SetDeletedAtAsync(db, "commerce_rfqs", old, oldRfq);
            await SetDeletedAtAsync(db, "commerce_buyer_organizations", old, oldOrganization, organizationWithLedger);
        }

        var summary = await new CommerceRetentionPurge(factory).PurgeAsync(now, 7);

        summary.Orders.Should().Be(2, "the old order of each tenant goes; the recent, live and invoiced ones stay");
        summary.OrderLines.Should().Be(1);
        summary.Rfqs.Should().Be(1);
        summary.BuyerOrganizations.Should().Be(1);
        await using (var db = factory.CreateDbContext())
        {
            var remaining = await db.Orders.IgnoreQueryFilters().Select(x => x.Id).ToListAsync();
            remaining.Should().NotContain([oldOrder, otherTenantOrder]);
            remaining.Should().Contain([recentOrder, liveOrder, invoicedOrder, keptOrderWithOldLine]);
            (await db.OrderLines.IgnoreQueryFilters().CountAsync(x => x.OrderId == oldOrder)).Should().Be(0, "lines go with their order");
            (await db.OrderLines.IgnoreQueryFilters().CountAsync(x => x.OrderId == keptOrderWithOldLine)).Should().Be(1);
            (await db.OrderApprovals.CountAsync(x => x.OrderId == oldOrder)).Should().Be(0);
            (await db.Rfqs.IgnoreQueryFilters().AnyAsync(x => x.Id == oldRfq)).Should().BeFalse();
            var organizations = await db.BuyerOrganizations.IgnoreQueryFilters().Select(x => x.Id).ToListAsync();
            organizations.Should().NotContain(oldOrganization);
            organizations.Should().Contain(organizationWithLedger, "a company with ledger rows is a legal record");
            (await db.ReceivableEntries.CountAsync(x => x.TenantKey == Tenant)).Should().Be(2, "ledger rows younger than 10 years stay");
            var audit = await db.AuditEvents.Where(x => x.TenantKey == Tenant && x.Action == "retention.purged").ToListAsync();
            audit.Should().ContainSingle().Which.Changes.Should().Contain("orders");
        }

        // A second run finds nothing more.
        (await new CommerceRetentionPurge(factory).PurgeAsync(now, 7)).Total.Should().Be(0);
        // A longer retention keeps everything that is left.
        (await new CommerceRetentionPurge(factory).PurgeAsync(now, 10)).Total.Should().Be(0);
    }

    [Fact]
    public async Task Ledger_rows_go_only_after_ten_years_and_only_together_with_their_order_keeping_the_balance()
    {
        var now = DateTimeOffset.UtcNow;
        var elevenYears = now.AddYears(-11);
        var organization = await AddOrganizationAsync(Tenant);
        var purgedOrder = await PlaceAsync(Tenant);       // soft-deleted 8 years ago, all ledger rows 11 years old
        var liveOrder = await PlaceAsync(Tenant);         // not deleted: its 11-year-old invoice stays
        var mixedOrder = await PlaceAsync(Tenant);        // soft-deleted, but one ledger row is only 5 years old
        await using (var db = factory.CreateDbContext())
        {
            CommerceReceivableEntryEntity Row(string kind, Guid? orderId, decimal amount, DateTimeOffset at, string reference) => new()
            {
                Id = Guid.NewGuid(), TenantKey = Tenant, OrganizationId = organization, Kind = kind, OrderId = orderId,
                Reference = reference, Amount = amount, OccurredAt = at, RecordedBy = "system",
            };
            db.ReceivableEntries.AddRange(
                Row(CommerceReceivableKinds.Invoice, purgedOrder, 100, elevenYears, "INV-P"),
                Row(CommerceReceivableKinds.Payment, purgedOrder, -60, elevenYears.AddDays(10), "PAY-P"),
                Row(CommerceReceivableKinds.Payment, null, -15, elevenYears, "BANK-OLD"),
                Row(CommerceReceivableKinds.Invoice, liveOrder, 70, elevenYears, "INV-L"),
                Row(CommerceReceivableKinds.Invoice, mixedOrder, 50, elevenYears, "INV-M"),
                Row(CommerceReceivableKinds.Payment, mixedOrder, -50, now.AddYears(-5), "PAY-M"),
                Row(CommerceReceivableKinds.Adjustment, null, 5, now.AddYears(-3), "ADJ-RECENT"));
            await db.SaveChangesAsync();
            db.Orders.RemoveRange(await db.Orders.Where(x => x.Id == purgedOrder || x.Id == mixedOrder).ToListAsync());
            await db.SaveChangesAsync();
            await SetDeletedAtAsync(db, "commerce_orders", now.AddYears(-8), purgedOrder, mixedOrder);
        }
        var balanceBefore = await BalanceAsync(organization);

        var summary = await new CommerceRetentionPurge(factory).PurgeAsync(now, 7, 10);

        summary.Orders.Should().Be(1);
        summary.LedgerEntries.Should().Be(3, "the purged order's invoice and payment, and the old unlinked payment");
        await using (var db = factory.CreateDbContext())
        {
            var orderIds = await db.Orders.IgnoreQueryFilters().Select(x => x.Id).ToListAsync();
            orderIds.Should().NotContain(purgedOrder);
            orderIds.Should().Contain([liveOrder, mixedOrder]);
            var references = await db.ReceivableEntries.Where(x => x.OrganizationId == organization).Select(x => x.Reference).ToListAsync();
            references.Should().NotContain(["INV-P", "PAY-P", "BANK-OLD"]);
            references.Should().Contain(["INV-L", "INV-M", "PAY-M", "ADJ-RECENT"]);
            // No ledger row names an order that no longer exists.
            (await db.ReceivableEntries.Where(x => x.OrderId != null)
                .AnyAsync(x => !db.Orders.IgnoreQueryFilters().Any(o => o.Id == x.OrderId))).Should().BeFalse();
            var carry = await db.ReceivableEntries
                .SingleAsync(x => x.OrganizationId == organization && x.Reference.StartsWith(CommerceRetentionPurge.CarryForwardPrefix));
            carry.Amount.Should().Be(25m, "100 - 60 - 15 carried forward");
            carry.Kind.Should().Be(CommerceReceivableKinds.Adjustment);
            carry.OrderId.Should().BeNull();
            var audit = await db.AuditEvents.Where(x => x.TenantKey == Tenant && x.Action == "retention.purged").ToListAsync();
            audit.Should().ContainSingle().Which.Changes.Should().Contain("ledgerEntries");
        }
        (await BalanceAsync(organization)).Should().Be(balanceBefore, "purging carries the company's balance forward");

        // The next run (even a year later) does not churn the carry-forward row, and the ledger is never cut below 10 years.
        (await new CommerceRetentionPurge(factory).PurgeAsync(now, 7, 10)).Total.Should().Be(0);
        (await new CommerceRetentionPurge(factory).PurgeAsync(now.AddYears(1), 7, 10)).LedgerEntries.Should().Be(0);
        var act = () => new CommerceRetentionPurge(factory).PurgeAsync(now, 7, 9);
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    private async Task<decimal> BalanceAsync(Guid organizationId)
    {
        await using var db = factory.CreateDbContext();
        return await db.ReceivableEntries.Where(x => x.OrganizationId == organizationId).SumAsync(x => x.Amount);
    }

    [Fact]
    public async Task Shipping_an_order_writes_the_order_shipped_event_with_the_customer_and_lines()
    {
        Guid organizationId;
        await using (var db = factory.CreateDbContext())
        {
            organizationId = Guid.NewGuid();
            db.BuyerOrganizations.Add(new CommerceBuyerOrganizationEntity
            {
                Id = organizationId, TenantKey = Tenant, Code = "KH-SHIP", LegalName = "Công ty CP Thực phẩm Sài Gòn", Status = "active",
                PaymentTerms = BuyerPaymentTerms.Prepaid, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var orderId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(orderId, Tenant, "buyer-ship", "pending", 200m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "FG-MANGO-DRY", "Xoài sấy", 4, 50m, "bag")],
            Purchase: new CommerceOrderPurchaseDetails("PO-778", "12 Lê Lợi, Quận 1, TP.HCM", ""), OrganizationId: organizationId);
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, orderId, Tenant, "buyer-ship", 200m, []));
        (await orders.UpdateOrderStatusAsync(orderId, Tenant, "confirmed", "pending", "operator-1")).Should().NotBeNull();
        (await ShippedEventsAsync(orderId)).Should().BeEmpty("confirming is not shipping");

        (await orders.UpdateOrderStatusAsync(orderId, Tenant, "shipped", "confirmed", "operator-1")).Should().NotBeNull();
        // Re-sending the same transition is refused by the status check and writes nothing new.
        (await orders.UpdateOrderStatusAsync(orderId, Tenant, "shipped", "confirmed", "operator-1")).Should().BeNull();

        var message = (await ShippedEventsAsync(orderId)).Should().ContainSingle().Subject;
        var shipped = JsonSerializer.Deserialize<CommerceOrderShippedV1>(message.Content)!;
        message.Id.Should().Be(shipped.EventId);
        shipped.TenantKey.Should().Be(Tenant);
        shipped.OrderId.Should().Be(orderId);
        shipped.OrderNumber.Should().Be(orderId.ToString("N")[..8].ToUpperInvariant());
        shipped.CustomerId.Should().Be(organizationId.ToString("D"));
        shipped.CustomerName.Should().Be("Công ty CP Thực phẩm Sài Gòn");
        shipped.OrganizationId.Should().Be(organizationId);
        shipped.BuyerUserId.Should().Be("buyer-ship");
        shipped.ShipTo.Should().Be("12 Lê Lợi, Quận 1, TP.HCM");
        shipped.PoNumber.Should().Be("PO-778");
        shipped.ShippedBy.Should().Be("operator-1");
        shipped.ShippedAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        var line = shipped.Lines.Should().ContainSingle().Subject;
        line.Sku.Should().Be("FG-MANGO-DRY");
        line.Quantity.Should().Be(4);
        line.Uom.Should().Be("bag");
        line.LotIds.Should().BeNull("Commerce does not know lots; Manufacturing resolves them from its reservations");
    }

    private async Task<List<CommerceOutboxMessageEntity>> ShippedEventsAsync(Guid orderId)
    {
        await using var db = factory.CreateDbContext();
        return await db.OutboxMessages
            .Where(x => x.Type == CommerceMessagingContract.OrderShippedRoutingKey && x.Content.Contains(orderId.ToString("D")))
            .ToListAsync();
    }

    private async Task<Guid> PlaceAsync(string tenant, int lines = 1)
    {
        var id = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(id, tenant, "buyer-r", "pending", 10m * lines, DateTimeOffset.UtcNow,
            Enumerable.Range(0, lines).Select(i => new CommerceOrderLineSnapshot(Guid.NewGuid(), $"SKU-{i}", "P", 1, 10m)).ToArray());
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, id, tenant, "buyer-r", 10m * lines, []));
        return id;
    }

    private async Task<Guid> AddRfqAsync(string tenant)
    {
        var id = Guid.NewGuid();
        await using var db = factory.CreateDbContext();
        db.Rfqs.Add(new CommerceRfqEntity
        {
            Id = id, TenantKey = tenant, BuyerUserId = "buyer-r", Status = "submitted", Message = "Báo giá xoài sấy", CreatedAt = DateTimeOffset.UtcNow,
            Lines = [new CommerceRfqLineEntity { Id = Guid.NewGuid(), TenantKey = tenant, RfqId = id, ProductId = Guid.NewGuid(), Quantity = 10 }],
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> AddOrganizationAsync(string tenant)
    {
        var id = Guid.NewGuid();
        await using var db = factory.CreateDbContext();
        db.BuyerOrganizations.Add(new CommerceBuyerOrganizationEntity
        {
            Id = id, TenantKey = tenant, Code = "KH-" + id.ToString("N")[..8], LegalName = "Old Co", Status = "active",
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
        });
        db.BuyerAddresses.Add(new CommerceBuyerAddressEntity { Id = Guid.NewGuid(), TenantKey = tenant, OrganizationId = id, Line = "1 Đường A" });
        await db.SaveChangesAsync();
        return id;
    }

    private static Task SetDeletedAtAsync(CommerceDbContext db, string table, DateTimeOffset deletedAt, params Guid[] ids) =>
        db.Database.ExecuteSqlRawAsync($"UPDATE {table} SET \"DeletedAt\" = {{0}} WHERE \"Id\" = ANY({{1}})", deletedAt, ids);

    private async Task<int> CountAsync(Func<CommerceDbContext, Task<int>> query)
    {
        await using var db = factory.CreateDbContext();
        return await query(db);
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>, IHisHopeDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
        public CommerceDbContext CreateDbContext(string? tenantKey = null) => CreateDbContext();
        public Task<CommerceDbContext> CreateDbContextAsync(string? tenantKey = null, CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
        public CommerceDbContext CreateDbContextForConnection(string connectionName) => CreateDbContext();
        public Task<CommerceDbContext> CreateDbContextForConnectionAsync(string connectionName, CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
        public IReadOnlyList<string> GetRegisteredConnectionNames() => ["CommerceDb"];
    }
}
