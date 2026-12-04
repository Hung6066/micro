using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceOrderPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("commerceintegration")
        .WithUsername("testuser")
        .WithPassword("testpass123!")
        .WithCleanUp(true)
        .Build();

    private CommerceDbContext db = null!;
    private PostgresCommerceOrderPersistence persistence = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        var options = new DbContextOptionsBuilder<CommerceDbContext>()
            .UseNpgsql(container.GetConnectionString())
            .Options;
        db = new CommerceDbContext(options);
        await db.Database.MigrateAsync();
        persistence = new PostgresCommerceOrderPersistence(
            new TestCommerceDbContextFactory(container.GetConnectionString()));
    }

    public async Task DisposeAsync()
    {
        await db.DisposeAsync();
        await container.DisposeAsync();
    }

    [Fact]
    public async Task Operator_order_list_filters_by_status_code_po_and_date()
    {
        var now = DateTimeOffset.UtcNow;
        async Task<Guid> Place(string status, string po, DateTimeOffset at)
        {
            var id = Guid.NewGuid();
            var order = new CommerceOrderSnapshot(id, "tenant-f", "buyer-f", status, 10m, at,
                [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "P", 1, 10m)], Purchase: new CommerceOrderPurchaseDetails(po, "", ""));
            await persistence.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(Guid.NewGuid(), 1, at, id, "tenant-f", "buyer-f", 10m, []));
            return id;
        }
        var first = await Place("pending", "PO-2026-001", now.AddDays(-3));
        var second = await Place("pending", "po-50%_off", now.AddDays(-1));
        await Place("credit_review", "OTHER", now);
        ICommerceOrderPersistence orders = persistence;

        async Task<Guid[]> Ids(CommerceOrderFilter filter) =>
            (await orders.GetOrdersFilteredPageAsync("tenant-f", CommerceRecordScope.Everything, filter, 0, 50)).Select(x => x.Id).ToArray();

        (await Ids(new CommerceOrderFilter(Status: "credit_review"))).Should().HaveCount(1);
        (await Ids(new CommerceOrderFilter(Search: "2026-001"))).Should().Equal(first);
        (await Ids(new CommerceOrderFilter(Search: first.ToString()[..8].ToUpperInvariant()))).Should().Equal(first);
        // % and _ are literal characters, not wildcards.
        (await Ids(new CommerceOrderFilter(Search: "50%_"))).Should().Equal(second);
        (await Ids(new CommerceOrderFilter(Search: "%"))).Should().Equal(second);
        (await Ids(new CommerceOrderFilter(From: now.AddDays(-2), To: now.AddMinutes(-1)))).Should().Equal(second);
        (await Ids(new CommerceOrderFilter(Search: "buyer-f"))).Should().HaveCount(3);
    }

    [Fact]
    public async Task Placing_an_order_empties_the_cart_and_notifies_in_the_same_transaction()
    {
        var factory = new TestCommerceDbContextFactory(container.GetConnectionString());
        var carts = new PostgresCommerceCartPersistence(factory);
        var productId = Guid.NewGuid();
        await carts.SaveCartAsync(new CommerceCartSnapshot("tenant-a", "buyer-c", [new CommerceCartLineSnapshot(productId, 3)]));

        var orderId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(orderId, "tenant-a", "buyer-c", "pending", 30m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(productId, "FG-A", "A", 3, 10m)]);
        var @event = new CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, orderId, "tenant-a", "buyer-c", 30m,
            [new CommerceOrderLineV1(productId.ToString(), "FG-A", 3, 10m)]);
        var notice = new CommerceNotificationSnapshot(Guid.NewGuid(), "tenant-a", "buyer-c", "Order placed", "placed", DateTimeOffset.UtcNow, false);
        ICommerceOrderPersistence orders = persistence;

        await orders.SaveOrderAndOutboxAsync(order, @event, new CommerceOrderPlacementEffects("buyer-c", notice));
        (await carts.GetCartAsync("tenant-a", "buyer-c")).Lines.Should().BeEmpty();
        (await db.Notifications.CountAsync(x => x.Id == notice.Id)).Should().Be(1);
        (await db.OutboxMessages.CountAsync(x => x.Type == "Saga.Payment.AuthorizationRequested.v1" || x.Content.Contains(orderId.ToString()))).Should().BeGreaterThan(0);

        // A replay of the same order must not empty a cart the buyer has filled again since.
        await carts.SaveCartAsync(new CommerceCartSnapshot("tenant-a", "buyer-c", [new CommerceCartLineSnapshot(productId, 1)]));
        await orders.SaveOrderAndOutboxAsync(order, @event, new CommerceOrderPlacementEffects("buyer-c", notice));
        (await carts.GetCartAsync("tenant-a", "buyer-c")).Lines.Should().ContainSingle();
        (await db.Notifications.CountAsync(x => x.Id == notice.Id)).Should().Be(1);
        (await db.OutboxMessages.CountAsync(x => x.Content.Contains(orderId.ToString()) && x.Type != "Commerce.OrderPlaced.v1")).Should().Be(1);
    }

    [Fact]
    public async Task Saves_order_and_outbox_atomically_and_deduplicates_replay()
    {
        var orderId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(
            orderId,
            "tenant-a",
            "buyer-a",
            "pending",
            25.50m,
            DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "FG-MANGO", "Mango", 2, 12.75m)]);
        var @event = new CommerceOrderPlacedV1(
            eventId,
            1,
            order.CreatedAt,
            orderId,
            order.TenantKey,
            order.BuyerUserId,
            order.TotalAmount,
            [new CommerceOrderLineV1(order.Lines[0].ProductId.ToString(), "FG-MANGO", 2, 12.75m)]);

        await persistence.SaveOrderAndOutboxAsync(order, @event);
        await persistence.SaveOrderAndOutboxAsync(order, @event);

        (await db.Orders.CountAsync(x => x.Id == orderId)).Should().Be(1);
        (await db.OrderLines.CountAsync(x => x.OrderId == orderId)).Should().Be(1);
        (await db.OutboxMessages.CountAsync(x => x.Id == eventId)).Should().Be(1);
        (await db.OutboxMessages.SingleAsync(x => x.Id == eventId)).Type.Should().Be("Commerce.OrderPlaced.v1");

        var loaded = await persistence.GetOrderAsync(orderId, "tenant-a");
        loaded.Should().NotBeNull();
        loaded!.Status.Should().Be("pending");
        loaded.Lines.Should().ContainSingle(line => line.Sku == "FG-MANGO" && line.Quantity == 2);
        (await persistence.GetOrdersAsync("tenant-a", "buyer-a")).Should().ContainSingle(x => x.Id == orderId);

        var updated = await persistence.UpdateOrderStatusAsync(orderId, "tenant-a", "confirmed", "pending");
        updated.Should().NotBeNull();
        updated!.Status.Should().Be("confirmed");
    }

    [Fact]
    public void Order_status_policy_rejects_skipping_a_state()
    {
        CommerceOrderStatusPolicy.CanTransition("pending", "shipped").Should().BeFalse();
        CommerceOrderStatusPolicy.CanTransition("confirmed", "shipped").Should().BeTrue();
    }

    [Fact]
    public async Task Concurrent_status_updates_use_compare_and_swap()
    {
        var orderId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(
            orderId,
            "tenant-a",
            "buyer-a",
            "pending",
            10m,
            DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU-1", "Product", 1, 10m)]);
        var @event = new CommerceOrderPlacedV1(
            Guid.NewGuid(), 1, order.CreatedAt, orderId, order.TenantKey, order.BuyerUserId,
            order.TotalAmount, [new CommerceOrderLineV1("SKU-1", "SKU-1", 1, 10m)]);
        await persistence.SaveOrderAndOutboxAsync(order, @event);

        var first = new PostgresCommerceOrderPersistence(
            new TestCommerceDbContextFactory(container.GetConnectionString()));
        var second = new PostgresCommerceOrderPersistence(
            new TestCommerceDbContextFactory(container.GetConnectionString()));
        var results = await Task.WhenAll(
            first.UpdateOrderStatusAsync(orderId, "tenant-a", "confirmed", "pending"),
            second.UpdateOrderStatusAsync(orderId, "tenant-a", "cancelled", "pending"));

        results.Count(result => result is not null).Should().Be(1);
        (await persistence.GetOrderAsync(orderId, "tenant-a"))!.Status.Should().BeOneOf("confirmed", "cancelled");
    }

    [Fact]
    public async Task Cancelling_an_order_writes_one_order_cancelled_event_with_the_status_change()
    {
        var orderId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(
            orderId, "tenant-a", "buyer-a", "pending", 10m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU-1", "Product", 1, 10m)]);
        await persistence.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(
            Guid.NewGuid(), 1, order.CreatedAt, orderId, order.TenantKey, order.BuyerUserId,
            order.TotalAmount, [new CommerceOrderLineV1("SKU-1", "SKU-1", 1, 10m)]));

        (await persistence.UpdateOrderStatusAsync(orderId, "tenant-a", "confirmed", "pending", "operator-1")).Should().NotBeNull();
        (await db.OutboxMessages.CountAsync(x => x.Type == CommerceMessagingContract.OrderCancelledRoutingKey)).Should().Be(0);

        (await persistence.UpdateOrderStatusAsync(orderId, "tenant-a", "cancelled", "confirmed", "operator-1")).Should().NotBeNull();
        // A stale second cancel loses the compare-and-swap and must not publish again.
        (await persistence.UpdateOrderStatusAsync(orderId, "tenant-a", "cancelled", "confirmed", "operator-1")).Should().BeNull();

        var message = await db.OutboxMessages.SingleAsync(x => x.Type == CommerceMessagingContract.OrderCancelledRoutingKey);
        var cancelled = System.Text.Json.JsonSerializer.Deserialize<CommerceOrderCancelledV1>(message.Content)!;
        cancelled.OrderId.Should().Be(orderId);
        cancelled.TenantKey.Should().Be("tenant-a");
        cancelled.CancelledBy.Should().Be("operator-1");
    }

    [Fact]
    public async Task Order_pages_are_newest_first_and_scoped_to_the_buyer()
    {
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        for (var i = 0; i < 5; i++)
        {
            var id = Guid.NewGuid();
            var order = new CommerceOrderSnapshot(id, "tenant-p", i % 2 == 0 ? "buyer-p" : "buyer-q", "pending", 10m, start.AddMinutes(i),
                [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "P", 1, 10m)]);
            await persistence.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(
                Guid.NewGuid(), 1, order.CreatedAt, id, "tenant-p", order.BuyerUserId, 10m, [new CommerceOrderLineV1("SKU", "SKU", 1, 10m)]));
        }

        var firstPage = await persistence.GetOrdersPageAsync("tenant-p", null, 0, 2);
        var secondPage = await persistence.GetOrdersPageAsync("tenant-p", null, 2, 2);
        var buyerOnly = await persistence.GetOrdersPageAsync("tenant-p", "buyer-p", 0, 10);

        firstPage.Select(x => x.CreatedAt).Should().BeInDescendingOrder();
        firstPage.Should().HaveCount(2);
        firstPage[0].Lines.Should().ContainSingle();
        secondPage.Select(x => x.Id).Should().NotIntersectWith(firstPage.Select(x => x.Id));
        buyerOnly.Should().HaveCount(3).And.OnlyContain(x => x.BuyerUserId == "buyer-p");
    }

    private sealed class TestCommerceDbContextFactory(string connectionString)
        : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<CommerceDbContext>()
                .UseNpgsql(connectionString)
                .Options;
            return new CommerceDbContext(options);
        }

        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
