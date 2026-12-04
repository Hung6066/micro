using FluentAssertions;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

[Collection("ManufacturingIntegration")]
public sealed class CommerceOrderAllocationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("manufacturingcommerce")
        .WithUsername("testuser")
        .WithPassword("testpass123!")
        .WithCleanUp(true)
        .Build();

    private ManufacturingDbContext db = null!;
    private ManufacturingReservationStore store = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        var factory = new TestDbContextFactory(container.GetConnectionString());
        db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        db.Lots.Add(new ManufacturingLotEntity
        {
            Id = Guid.NewGuid(),
            TenantKey = "tenant-a",
            Sku = "FG-MANGO",
            Quantity = 50,
            Uom = "kg",
            Disposition = "Released",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        store = new ManufacturingReservationStore(factory);
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await container.DisposeAsync();
    }

    [Fact]
    public async Task Allocates_order_and_deduplicates_same_order_replay()
    {
        var orderId = Guid.NewGuid();
        var order = new CommerceOrderPlacedV1(
            Guid.NewGuid(),
            1,
            DateTimeOffset.UtcNow,
            orderId,
            "tenant-a",
            "buyer-a",
            100,
            [new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-MANGO", 20, 5)]);

        var first = await store.AllocateCommerceOrderAsync(order);
        var replay = await store.AllocateCommerceOrderAsync(order with { EventId = Guid.NewGuid() });

        first.Error.Should().BeNull();
        first.Allocations.Should().ContainSingle();
        replay.Error.Should().BeNull();
        replay.Allocations.Should().BeEmpty();
        (await db.LotReservations.CountAsync(x => x.ReferenceId == orderId)).Should().Be(1);
        (await db.EventReceipts.CountAsync(x => x.EventType == "Commerce.OrderPlaced.v1")).Should().Be(1);
    }

    [Fact]
    public async Task Concurrent_delivery_of_the_same_order_has_one_side_effect()
    {
        var order = new CommerceOrderPlacedV1(
            Guid.NewGuid(),
            1,
            DateTimeOffset.UtcNow,
            Guid.NewGuid(),
            "tenant-a",
            "buyer-a",
            100,
            [new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-MANGO", 20, 5)]);

        var results = await Task.WhenAll(
            store.AllocateCommerceOrderAsync(order),
            store.AllocateCommerceOrderAsync(order with { EventId = Guid.NewGuid() }));

        results.Should().OnlyContain(result => result.Error == null);
        results.SelectMany(result => result.Allocations).Should().ContainSingle();

        await using var verificationDb = new TestDbContextFactory(container.GetConnectionString()).CreateDbContext();
        (await verificationDb.LotReservations.CountAsync(x => x.ReferenceId == order.OrderId)).Should().Be(1);
        (await verificationDb.EventReceipts.CountAsync(x => x.EventType == "Commerce.OrderPlaced.v1" && x.AggregateId == order.OrderId.ToString())).Should().Be(1);
    }

    [Fact]
    public async Task Rejects_whole_order_when_a_line_cannot_be_met_and_reports_the_reason()
    {
        db.Lots.Add(new ManufacturingLotEntity
        {
            Id = Guid.NewGuid(), TenantKey = "tenant-a", LotCode = "LOT-PINE-1", Sku = "FG-PINE", Quantity = 100, Uom = "kg",
            Disposition = "Released", CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        var order = NewOrder(
            new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-PINE", 10, 5),
            new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-MANGO", 80, 5));

        var outcome = await store.AllocateCommerceOrderAsync(order);

        outcome.Error.Should().BeNull();
        outcome.RejectionReason.Should().Be("insufficient_atp");
        outcome.Allocations.Should().BeEmpty();
        await using var verify = NewDb();
        (await verify.LotReservations.CountAsync(x => x.ReferenceId == order.OrderId)).Should().Be(0, "allocation is all-or-nothing");
        var result = await ReadAllocationResultAsync(verify, order.OrderId);
        result.Status.Should().Be(CommerceOrderAllocationStatuses.Rejected);
        result.FailedSku.Should().Be("FG-MANGO");
        (await verify.EventReceipts.CountAsync(x => x.AggregateId == order.OrderId.ToString())).Should().Be(1, "a replay must not re-run a rejected order");
    }

    [Fact]
    public async Task Converts_ordered_unit_to_product_base_unit_before_reserving()
    {
        await SeedUomsAsync("kg", "bag");
        db.Products.Add(new ManufacturingProductEntity
        {
            Id = Guid.NewGuid(), TenantKey = "tenant-a", Sku = "FG-MANGO", Name = "Mango", BaseUomCode = "kg", Active = true, CreatedAt = DateTimeOffset.UtcNow,
        });
        db.UomConversions.Add(new ManufacturingUomConversionEntity
        {
            Id = Guid.NewGuid(), FromCode = "bag", ToCode = "kg", Factor = 0.1m, Active = true, CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        var order = NewOrder(new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-MANGO", 30, 85000, "bag"));

        var outcome = await store.AllocateCommerceOrderAsync(order);

        outcome.RejectionReason.Should().BeNull();
        await using var verify = NewDb();
        (await verify.LotReservations.Where(x => x.ReferenceId == order.OrderId).SumAsync(x => x.Quantity)).Should().Be(3m, "30 bags × 0.1 kg");
        var result = await ReadAllocationResultAsync(verify, order.OrderId);
        result.Status.Should().Be(CommerceOrderAllocationStatuses.Allocated);
        result.Lines.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new ManufacturingOrderAllocationLineV1("FG-MANGO", 30, "bag", 3m, "kg"));
    }

    [Fact]
    public async Task Rejects_unit_without_conversion()
    {
        await SeedUomsAsync("kg", "bag");
        db.Products.Add(new ManufacturingProductEntity
        {
            Id = Guid.NewGuid(), TenantKey = "tenant-a", Sku = "FG-MANGO", Name = "Mango", BaseUomCode = "kg", Active = true, CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();

        var outcome = await store.AllocateCommerceOrderAsync(NewOrder(new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-MANGO", 3, 1, "box")));

        outcome.RejectionReason.Should().Be("uom_conversion_missing");
    }

    private async Task SeedUomsAsync(params string[] codes)
    {
        foreach (var code in codes)
        {
            if (!await db.Uoms.AnyAsync(x => x.Code == code))
                db.Uoms.Add(new ManufacturingUomEntity { Id = Guid.NewGuid(), Code = code, Name = code, Dimension = "Count", Active = true, CreatedAt = DateTimeOffset.UtcNow });
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Cancelling_an_allocated_order_releases_its_reservations_once()
    {
        var order = NewOrder(new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-MANGO", 20, 5));
        (await store.AllocateCommerceOrderAsync(order)).Allocations.Should().ContainSingle();
        var cancelled = new CommerceOrderCancelledV1(Guid.NewGuid(), 1, DateTimeOffset.UtcNow, order.OrderId, "tenant-a", "operator-1");

        var released = await store.ReleaseCommerceOrderAsync(cancelled);
        var replay = await store.ReleaseCommerceOrderAsync(cancelled with { EventId = Guid.NewGuid() });

        released.Should().Be(1);
        replay.Should().Be(0);
        await using var verify = NewDb();
        (await verify.LotReservations.Where(x => x.ReferenceId == order.OrderId).Select(x => x.Status).ToListAsync())
            .Should().OnlyContain(status => status == "Released");
        (await verify.InventoryTransactions.CountAsync(x => x.TransactionType == "Unreserve")).Should().Be(1);
    }

    [Fact]
    public async Task An_order_cancelled_before_its_placement_event_is_never_allocated()
    {
        var order = NewOrder(new CommerceOrderLineV1(Guid.NewGuid().ToString(), "FG-MANGO", 20, 5));
        (await store.ReleaseCommerceOrderAsync(
            new CommerceOrderCancelledV1(Guid.NewGuid(), 1, DateTimeOffset.UtcNow, order.OrderId, "tenant-a"))).Should().Be(0);

        var outcome = await store.AllocateCommerceOrderAsync(order);

        outcome.RejectionReason.Should().Be("order_cancelled");
        await using var verify = NewDb();
        (await verify.LotReservations.CountAsync(x => x.ReferenceId == order.OrderId)).Should().Be(0);
        (await ReadAllocationResultAsync(verify, order.OrderId)).Status.Should().Be(CommerceOrderAllocationStatuses.Rejected);
    }

    private static CommerceOrderPlacedV1 NewOrder(params CommerceOrderLineV1[] lines) =>
        new(Guid.NewGuid(), 1, DateTimeOffset.UtcNow, Guid.NewGuid(), "tenant-a", "buyer-a", 100, lines);

    private ManufacturingDbContext NewDb() => new TestDbContextFactory(container.GetConnectionString()).CreateDbContext();

    private static async Task<ManufacturingOrderAllocationResultV1> ReadAllocationResultAsync(ManufacturingDbContext verify, Guid orderId)
    {
        var messages = await verify.OutboxMessages
            .Where(x => x.Type == CommerceMessagingContract.OrderAllocationResultRoutingKey)
            .ToListAsync();
        return messages
            .Select(x => System.Text.Json.JsonSerializer.Deserialize<ManufacturingOrderAllocationResultV1>(
                x.Content, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!)
            .Should().ContainSingle(x => x.OrderId == orderId).Subject;
    }

    private sealed class TestDbContextFactory(string connectionString)
        : IDbContextFactory<ManufacturingDbContext>
    {
        public ManufacturingDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<ManufacturingDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            return new ManufacturingDbContext(options);
        }

        public Task<ManufacturingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
