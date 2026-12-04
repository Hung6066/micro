using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceRfqPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("commercerefquotes")
        .WithUsername("testuser")
        .WithPassword("testpass123!")
        .WithCleanUp(true)
        .Build();

    private PostgresCommerceRfqPersistence persistence = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        var factory = new TestCommerceDbContextFactory(container.GetConnectionString());
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        persistence = new PostgresCommerceRfqPersistence(factory);
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    [Fact]
    public async Task Persists_quotes_with_lines_and_tenant_scope()
    {
        var id = Guid.NewGuid();
        var rfq = new CommerceRfqSnapshot(
            id, "tenant-a", "buyer-a", "submitted", "Need export pricing", null, null,
            DateTimeOffset.UtcNow, null,
            [new CommerceRfqLineSnapshot(Guid.NewGuid(), 12, "Private label")]);

        await persistence.SaveRfqAsync(rfq);
        (await persistence.GetRfqsAsync("tenant-a", "buyer-a"))
            .Should().ContainSingle().Which.Should().BeEquivalentTo(rfq, options => options.Excluding(x => x.CreatedAt).Excluding(x => x.Version));
        (await persistence.GetRfqsAsync("other-tenant", "buyer-a")).Should().BeEmpty();

        var updated = await persistence.UpdateRfqAsync(id, "tenant-a", "quoted", 1250m, "Available in 10 days");
        updated.Should().NotBeNull();
        updated!.Status.Should().Be("quoted");
        updated.QuotedTotal.Should().Be(1250m);
        updated.OperatorNotes.Should().Be("Available in 10 days");
    }

    [Fact]
    public async Task A_quote_priced_per_line_becomes_one_order_at_the_quoted_prices()
    {
        var factory = new TestCommerceDbContextFactory(container.GetConnectionString());
        var catalog = new PostgresCommerceCatalogPersistence(factory);
        var orders = new PostgresCommerceOrderPersistence(factory);
        var mango = new CommerceProductSnapshot(Guid.NewGuid(), "tenant-q", "MANGO", "Mango", "", 100_000m, 90_000m, 1, false, false);
        var pine = new CommerceProductSnapshot(Guid.NewGuid(), "tenant-q", "PINE", "Pineapple", "", 80_000m, 70_000m, 1, false, false);
        await catalog.SaveProductsAsync([mango, pine]);
        var workflow = new His.Hope.CommerceService.Application.Customer.CommerceRfqWorkflow(persistence, catalog);

        var rfq = await workflow.CreateAsync("tenant-q", "buyer-q", "export lot",
            [new CommerceRfqLineSnapshot(mango.Id, 100, null), new CommerceRfqLineSnapshot(pine.Id, 50, null)]);
        rfq.Should().NotBeNull();

        // Every line must be priced; the total is the sum of the lines.
        var missing = () => workflow.RespondWithLinePricesAsync(rfq!.Id, "tenant-q", "quoted", 0, "", null,
            new Dictionary<Guid, decimal> { [mango.Id] = 85_000m }, "VND");
        await missing.Should().ThrowAsync<His.Hope.CommerceService.Application.Customer.CommerceQuoteException>();
        var quoted = await workflow.RespondWithLinePricesAsync(rfq!.Id, "tenant-q", "quoted", 1m, "net 30", null,
            new Dictionary<Guid, decimal> { [mango.Id] = 85_000m, [pine.Id] = 65_000.4m }, "VND");
        quoted!.QuotedTotal.Should().Be(11_750_000m); // 65 000,4 rounds to 65 000 VND per unit
        quoted.HasLinePrices.Should().BeTrue();

        var accepted = await persistence.DecideRfqAsync(rfq.Id, "tenant-q", "buyer-q", "accepted", DateTimeOffset.UtcNow);
        accepted!.Status.Should().Be("accepted");

        var orderId = Guid.NewGuid();
        var order = CommerceOrderAggregate.Create("tenant-q", "buyer-q",
            new CommerceCartSnapshot("tenant-q", "buyer-q", accepted.Lines.Select(l => new CommerceCartLineSnapshot(l.ProductId, l.Quantity)).ToArray()),
            new CommerceProfileSnapshot("tenant-q", "buyer-q", "", "", "", "", "retail"), [mango, pine], orderId: orderId,
            agreedUnitPrices: accepted.Lines.ToDictionary(l => l.ProductId, l => l.QuotedUnitPrice!.Value))!.Snapshot;
        order.Lines.Should().Contain(l => l.ProductId == mango.Id && l.UnitPrice == 85_000m);
        order.Lines.Should().Contain(l => l.ProductId == pine.Id && l.UnitPrice == 65_000m);
        order.TotalAmount.Should().Be(quoted.QuotedTotal!.Value);
        var placed = new His.Hope.Contracts.Commerce.CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, orderId, "tenant-q", "buyer-q", order.TotalAmount, []);

        await orders.SaveOrderAndOutboxAsync(order, placed, new CommerceOrderPlacementEffects(null, null, rfq.Id));
        (await persistence.GetRfqAsync(rfq.Id, "tenant-q"))!.OrderId.Should().Be(orderId);

        // A second order for the same quote is refused and rolls back whole.
        var second = order with { Id = Guid.NewGuid() };
        var again = () => orders.SaveOrderAndOutboxAsync(second, placed with { EventId = Guid.NewGuid(), OrderId = second.Id },
            new CommerceOrderPlacementEffects(null, null, rfq.Id));
        await again.Should().ThrowAsync<InvalidOperationException>();
        (await orders.GetOrderAsync(second.Id, "tenant-q")).Should().BeNull();
    }

    private sealed class TestCommerceDbContextFactory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
