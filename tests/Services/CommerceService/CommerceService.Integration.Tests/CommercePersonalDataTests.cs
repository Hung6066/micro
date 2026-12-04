using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommercePersonalDataTests : IAsyncLifetime
{
    private const string Tenant = "tenant-pd";
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commercepd").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();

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
    public async Task Export_holds_everything_and_erasure_keeps_only_accounting_records()
    {
        var profiles = new PostgresCommerceProfilePersistence(factory);
        var carts = new PostgresCommerceCartPersistence(factory);
        var orders = new PostgresCommerceOrderPersistence(factory);
        var notices = new PostgresCommerceNotificationPersistence(factory);
        var organizations = new PostgresCommerceOrganizationPersistence(factory);
        var company = await organizations.CreateAsync(new BuyerOrganizationSnapshot(Guid.Empty, Tenant, "PDCO", "PD Co", "0300000001",
            "active", "standard", "prepaid", null, "VND", null, null, "", default, default));
        await organizations.UpsertMemberAsync(company!.Id, Tenant, "person-1", "purchaser", null);
        await profiles.SaveProfileAsync(new CommerceProfileSnapshot(Tenant, "person-1", "Nguyen Van A", "a@example.com", "0900000000", "PD Co", "standard", "0300000001", "1 Le Loi"));
        await carts.SaveCartAsync(new CommerceCartSnapshot(Tenant, "person-1", [new CommerceCartLineSnapshot(Guid.NewGuid(), 2)]));
        await carts.SaveCartAsync(new CommerceCartSnapshot(Tenant, $"person-1#org:{company.Id:D}", [new CommerceCartLineSnapshot(Guid.NewGuid(), 1)]));
        await notices.SaveNotificationAsync(new CommerceNotificationSnapshot(Guid.NewGuid(), Tenant, "person-1", "t", "m", DateTimeOffset.UtcNow, false));
        var orderId = Guid.NewGuid();
        await orders.SaveOrderAndOutboxAsync(new CommerceOrderSnapshot(orderId, Tenant, "person-1", "pending", 10m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "P", 1, 10m)], Purchase: new CommerceOrderPurchaseDetails("PO-1", "1 Le Loi", "")),
            new CommerceOrderPlacedV1(Guid.NewGuid(), 1, DateTimeOffset.UtcNow, orderId, Tenant, "person-1", 10m, []));

        var data = new CommercePersonalData(factory);
        var export = await data.ExportAsync(Tenant, "person-1", default);
        export.Profile.Should().NotBeNull();
        export.Orders.Should().HaveCount(1);
        export.Carts.Should().HaveCount(2);
        export.Notifications.Should().HaveCount(1);
        export.CompanyMemberships.Should().HaveCount(1);

        var erased = await data.EraseAsync(Tenant, "person-1", "Yêu cầu xóa qua e-mail ngày 04/12", default);
        erased.Should().Be(new CommercePersonalDataErasure(true, 2, 1, 1, 1, 0));
        var profile = await profiles.GetProfileAsync(Tenant, "person-1", null);
        profile.DisplayName.Should().Be(CommercePersonalData.ErasedName);
        profile.Email.Should().BeEmpty();
        profile.Phone.Should().BeEmpty();
        (await carts.GetCartAsync(Tenant, "person-1")).Lines.Should().BeEmpty();
        (await notices.GetNotificationsAsync(Tenant, "person-1")).Should().BeEmpty();
        (await organizations.ListMembershipsOfUserAsync(Tenant, "person-1")).Should().BeEmpty();
        (await orders.GetOrderAsync(orderId, Tenant)).Should().NotBeNull("orders are accounting records and are kept");
    }

    [Fact]
    public async Task Retention_deletes_only_old_notifications_and_untouched_carts()
    {
        var notices = new PostgresCommerceNotificationPersistence(factory);
        var carts = new PostgresCommerceCartPersistence(factory);
        await notices.SaveNotificationAsync(new CommerceNotificationSnapshot(Guid.NewGuid(), Tenant, "r-1", "old", "m", DateTimeOffset.UtcNow.AddDays(-400), true));
        await notices.SaveNotificationAsync(new CommerceNotificationSnapshot(Guid.NewGuid(), Tenant, "r-1", "new", "m", DateTimeOffset.UtcNow, false));
        await carts.SaveCartAsync(new CommerceCartSnapshot(Tenant, "r-1", [new CommerceCartLineSnapshot(Guid.NewGuid(), 1)]));
        await carts.SaveCartAsync(new CommerceCartSnapshot(Tenant, "r-2", [new CommerceCartLineSnapshot(Guid.NewGuid(), 1)]));
        await using (var db = factory.CreateDbContext())
            await db.Carts.Where(x => x.UserId == "r-2").ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, DateTimeOffset.UtcNow.AddDays(-200)));

        var (notifications, removedCarts) = await new CommercePersonalData(factory).PurgeAsync(Tenant, TimeSpan.FromDays(365), TimeSpan.FromDays(180), default);
        notifications.Should().Be(1);
        removedCarts.Should().Be(1);
        (await carts.GetCartAsync(Tenant, "r-1")).Lines.Should().ContainSingle();
        (await carts.GetCartAsync(Tenant, "r-2")).Lines.Should().BeEmpty();
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
