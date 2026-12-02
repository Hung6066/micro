using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

/// <summary>Manufacturing → Commerce facts: product master mirror and allocation results.</summary>
public sealed class CommerceManufacturingSyncTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("commercesync")
        .WithUsername("testuser")
        .WithPassword("testpass123!")
        .WithCleanUp(true)
        .Build();

    private TestFactory factory = null!;
    private PostgresCommerceManufacturingSync sync = null!;
    private PostgresCommerceCatalogPersistence catalog = null!;
    private PostgresCommerceOrderPersistence orders = null!;
    private RecordingNotifications notifications = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new TestFactory(container.GetConnectionString());
        await using (var db = factory.CreateDbContext())
            await db.Database.MigrateAsync();
        notifications = new RecordingNotifications();
        sync = new PostgresCommerceManufacturingSync(factory, notifications);
        catalog = new PostgresCommerceCatalogPersistence(factory);
        orders = new PostgresCommerceOrderPersistence(factory);
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    [Fact]
    public async Task Product_changes_upsert_the_mirror_ignore_stale_facts_and_retire_selling_products()
    {
        var t0 = DateTimeOffset.UtcNow;
        await catalog.SaveProductsAsync([new CommerceProductSnapshot(
            Guid.NewGuid(), "tenant-a", "FX-MANGO", "Xoài sấy", "", 85m, 72m, 1, true, true, GalleryImageUrls: [])]);

        await sync.ApplyProductChangedAsync(new("tenant-a", "fx-mango", Guid.NewGuid(), "Mango dried", "bag", true, t0));
        await sync.ApplyProductChangedAsync(new("tenant-a", "FX-MANGO", Guid.NewGuid(), "Stale name", "kg", true, t0.AddMinutes(-5)));

        var mirror = (await sync.GetManufacturingProductsAsync("tenant-a")).Should().ContainSingle().Subject;
        mirror.Sku.Should().Be("FX-MANGO");
        mirror.Name.Should().Be("Mango dried");
        mirror.BaseUomCode.Should().Be("bag");
        (await catalog.GetProductsAsync("tenant-a")).Should().ContainSingle();

        await sync.ApplyProductChangedAsync(new("tenant-a", "FX-MANGO", mirror.ManufacturingProductId, "Mango dried", "bag", false, t0.AddMinutes(1)));

        (await catalog.GetProductsAsync("tenant-a")).Should().BeEmpty("a SKU the factory retired must not stay on sale");
        (await sync.GetManufacturingProductsAsync("tenant-a")).Single().Active.Should().BeFalse();
    }

    [Fact]
    public async Task Allocation_result_updates_the_order_once_and_notifies_the_buyer()
    {
        var order = new CommerceOrderSnapshot(
            Guid.NewGuid(), "tenant-a", "buyer-1", "pending", 170m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "FX-MANGO", "Xoài sấy", 2, 85m, "bag")]);
        var placed = new CommerceOrderPlacedV1(
            Guid.NewGuid(), 1, order.CreatedAt, order.Id, order.TenantKey, order.BuyerUserId, order.TotalAmount,
            [new CommerceOrderLineV1(order.Lines[0].ProductId.ToString(), "FX-MANGO", 2, 85m, "bag")]);
        await orders.SaveOrderAndOutboxAsync(order, placed);

        var saved = await orders.GetOrderAsync(order.Id, "tenant-a");
        saved!.FulfillmentStatus.Should().Be(CommerceFulfillmentStatuses.AwaitingAllocation);
        saved.Lines.Single().Uom.Should().Be("bag");

        var at = DateTimeOffset.UtcNow;
        var applied = await sync.ApplyAllocationResultAsync("tenant-a", order.Id, CommerceFulfillmentStatuses.AllocationFailed, "insufficient_atp", at);
        var replay = await sync.ApplyAllocationResultAsync("tenant-a", order.Id, CommerceFulfillmentStatuses.AllocationFailed, "insufficient_atp", at);

        applied!.FulfillmentStatus.Should().Be(CommerceFulfillmentStatuses.AllocationFailed);
        applied.FulfillmentReason.Should().Be("insufficient_atp");
        applied.Status.Should().Be("pending", "the commercial status stays an operator decision");
        replay.Should().BeNull();
        notifications.Saved.Should().ContainSingle(n => n.UserId == "buyer-1" && n.Message.Contains("không đủ tồn kho"));
    }

    private sealed class RecordingNotifications : ICommerceNotificationPersistence
    {
        public List<CommerceNotificationSnapshot> Saved { get; } = [];
        public Task<IReadOnlyList<CommerceNotificationSnapshot>> GetNotificationsAsync(string tenantKey, string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CommerceNotificationSnapshot>>(Saved);
        public Task SaveNotificationAsync(CommerceNotificationSnapshot notification, CancellationToken cancellationToken = default)
        {
            Saved.Add(notification);
            return Task.CompletedTask;
        }
        public Task MarkAsReadAsync(Guid id, string tenantKey, string userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class TestFactory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
