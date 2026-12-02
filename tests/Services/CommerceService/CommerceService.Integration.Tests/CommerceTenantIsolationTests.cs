using System.Text;
using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Messaging;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using His.Hope.Contracts.Messaging;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

/// <summary>
/// ADR 019 P0: the application barrier on its own (superuser test database, no RLS). Lookups
/// filter by Id AND tenant, a foreign id is indistinguishable from an unknown one, a foreign id
/// is never re-keyed, and every save is checked against the current tenant.
/// </summary>
public sealed class CommerceTenantIsolationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("commerceisolation")
        .WithUsername("testuser")
        .WithPassword("testpass123!")
        .WithCleanUp(true)
        .Build();

    private Factory factory = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new Factory(container.GetConnectionString());
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    [Fact]
    public async Task A_foreign_order_id_looks_exactly_like_an_unknown_id()
    {
        var orders = new PostgresCommerceOrderPersistence(factory);
        var foreignOrder = await SaveOrderAsync(orders, "tenant-b");

        (await orders.GetOrderAsync(foreignOrder, "tenant-a")).Should().BeNull();
        (await orders.GetOrderAsync(Guid.NewGuid(), "tenant-a")).Should().BeNull();
        (await orders.UpdateOrderStatusAsync(foreignOrder, "tenant-a", "confirmed", "pending")).Should().BeNull();
        (await orders.GetOrderAsync(foreignOrder, "tenant-b"))!.Status.Should().Be("pending", "the foreign order is untouched");
    }

    [Fact]
    public async Task Saving_a_product_with_a_foreign_id_never_re_keys_the_other_tenants_row()
    {
        var catalog = new PostgresCommerceCatalogPersistence(factory);
        var id = Guid.NewGuid();
        await catalog.SaveProductsAsync([Product(id, "tenant-b", "B-ORIGINAL")]);

        await FluentActions.Awaiting(() => catalog.SaveProductsAsync([Product(id, "tenant-a", "A-HIJACK")]))
            .Should().ThrowAsync<DbUpdateException>("the id collides on insert instead of moving tenant-b's row");

        (await catalog.GetAllProductsAsync("tenant-b")).Should().ContainSingle(x => x.Id == id && x.Sku == "B-ORIGINAL");
        (await catalog.GetAllProductsAsync("tenant-a")).Should().BeEmpty();
    }

    [Fact]
    public async Task Saving_a_notification_with_a_foreign_id_never_re_keys_the_other_tenants_row()
    {
        var notifications = new PostgresCommerceNotificationPersistence(factory);
        var id = Guid.NewGuid();
        await notifications.SaveNotificationAsync(new CommerceNotificationSnapshot(id, "tenant-b", "user", "B", "B", DateTimeOffset.UtcNow, false));

        await FluentActions.Awaiting(() => notifications.SaveNotificationAsync(
                new CommerceNotificationSnapshot(id, "tenant-a", "user", "A", "A", DateTimeOffset.UtcNow, false)))
            .Should().ThrowAsync<DbUpdateException>();
        await notifications.MarkAsReadAsync(id, "tenant-a", "user");

        var stored = (await notifications.GetNotificationsAsync("tenant-b", "user")).Should().ContainSingle().Subject;
        stored.Title.Should().Be("B");
        stored.IsRead.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Persistence_never_treats_an_empty_tenant_as_all_tenants(string tenant)
    {
        await FluentActions.Awaiting(() => new PostgresCommerceOrderPersistence(factory).GetOrdersAsync(tenant))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => new PostgresCommerceCatalogPersistence(factory).GetAllProductsAsync(tenant))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => new PostgresCommerceRfqPersistence(factory).GetRfqsAsync(tenant))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => new PostgresCommerceNotificationPersistence(factory).GetNotificationsAsync(tenant, "user"))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Save_changes_refuses_a_row_of_another_tenant_or_without_a_tenant()
    {
        await using (var db = factory.CreateDbContext())
        using (HisHopeTenantScope.Begin("tenant-a"))
        {
            db.Notifications.Add(Notification("tenant-b"));
            await FluentActions.Awaiting(() => db.SaveChangesAsync())
                .Should().ThrowAsync<CommerceTenantIntegrityException>().WithMessage("tenant_key_mismatch*");
        }

        await using (var db = factory.CreateDbContext())
        {
            db.Notifications.Add(Notification(" "));
            await FluentActions.Awaiting(() => db.SaveChangesAsync())
                .Should().ThrowAsync<CommerceTenantIntegrityException>().WithMessage("tenant_key_required*");
        }

        await using (var db = factory.CreateDbContext())
        using (HisHopeTenantScope.Begin("tenant-a"))
        {
            db.Notifications.Add(Notification("tenant-a"));
            (await db.SaveChangesAsync()).Should().Be(1);
        }
    }

    [Fact]
    public void Consumers_take_the_tenant_from_the_envelope_and_reject_missing_or_mismatching_tenants()
    {
        CommerceEnvelopeTenant.Resolve(Headers("tenant-a"), "tenant-a").Should().Be("tenant-a");
        CommerceEnvelopeTenant.Resolve(new Dictionary<string, object>
        {
            [IntegrationEventTransportHeaders.TenantKey] = Encoding.UTF8.GetBytes(" tenant-a ")
        }, "tenant-a").Should().Be("tenant-a", "RabbitMQ delivers string headers as bytes");

        FluentActions.Invoking(() => CommerceEnvelopeTenant.Resolve(new Dictionary<string, object>(), "tenant-a"))
            .Should().Throw<CommerceEventTenantException>().WithMessage("event_missing_tenant");
        FluentActions.Invoking(() => CommerceEnvelopeTenant.Resolve(null, "tenant-a"))
            .Should().Throw<CommerceEventTenantException>().WithMessage("event_missing_tenant");
        FluentActions.Invoking(() => CommerceEnvelopeTenant.Resolve(Headers("tenant-a"), "tenant-b"))
            .Should().Throw<CommerceEventTenantException>().WithMessage("event_tenant_mismatch");
        new CommerceEventTenantException("x").Should().BeAssignableTo<InvalidOperationException>(
            "consumers dead-letter InvalidOperationException without requeue");
    }

    private static Dictionary<string, object> Headers(string tenant) => new()
    {
        [IntegrationEventTransportHeaders.EventType] = "x",
        [IntegrationEventTransportHeaders.TenantKey] = tenant,
    };

    private static async Task<Guid> SaveOrderAsync(PostgresCommerceOrderPersistence orders, string tenant)
    {
        var orderId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(orderId, tenant, "buyer", "pending", 10m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "Product", 1, 10m)]);
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(
            Guid.NewGuid(), 1, order.CreatedAt, orderId, tenant, "buyer", 10m, [new CommerceOrderLineV1("SKU", "SKU", 1, 10m)]));
        return orderId;
    }

    private static CommerceProductSnapshot Product(Guid id, string tenant, string sku) =>
        new(id, tenant, sku, sku, "", 10m, 8m, 1, true, true, GalleryImageUrls: []);

    private static CommerceNotificationEntity Notification(string tenant) => new()
    {
        Id = Guid.NewGuid(), TenantKey = tenant, UserId = "user", Title = "t", Message = "m", CreatedAt = DateTimeOffset.UtcNow
    };

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>()
            .UseNpgsql(connectionString)
            .AddInterceptors(new CommerceTenantIntegrityInterceptor(new HttpContextAccessor()))
            .Options);
    }
}
