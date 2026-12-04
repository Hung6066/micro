using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Application.Pricing;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceOrganizationBackfillTests : IAsyncLifetime
{
    private const string Tenant = "tenant-bf";
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commercebackfill").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();

    private Factory factory = null!;
    private PostgresCommerceOrganizationPersistence organizations = null!;
    private CommerceOrganizationBackfill backfill = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new Factory(container.GetConnectionString());
        await using (var db = factory.CreateDbContext())
            await db.Database.MigrateAsync();
        organizations = new PostgresCommerceOrganizationPersistence(factory);
        backfill = new CommerceOrganizationBackfill(factory, organizations, CommercePricingPolicy.Default);

        var profiles = new PostgresCommerceProfilePersistence(factory);
        async Task Profile(string user, string company, string taxCode, string address, string tier)
        {
            await profiles.SaveProfileAsync(new CommerceProfileSnapshot(Tenant, user, user, user + "@example.com", "", company, tier, taxCode, address));
            await Task.Delay(5); // stable "oldest profile first" order
        }
        await Profile("an-1", "CÔNG TY TNHH TÂM AN", "0109973247", "Số 60 LK5, Hà Nội", "wholesale");
        await Profile("an-2", "Tâm An", "0109 973 247", "", "distributor");
        await Profile("misa-1", "Công ty Cổ phần MISA", "", "", "standard");
        await Profile("misa-2", "CTY CP MISA", "", "", "standard");
        await Profile("branch-1", "Tâm An chi nhánh HCM", "0109973247-001", "", "standard");
        await Profile("retail-1", "", "", "", "standard");

        var orders = new PostgresCommerceOrderPersistence(factory);
        var order = new CommerceOrderSnapshot(Guid.NewGuid(), Tenant, "an-2", "pending", 10m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "P", 1, 10m)]);
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, order.Id, Tenant, "an-2", 10m,
            [new CommerceOrderLineV1("SKU", "SKU", 1, 10m)]));
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    [Fact]
    public async Task Merges_by_tax_code_then_by_name_and_leaves_retail_buyers_alone()
    {
        var dry = await backfill.RunAsync(Tenant, dryRun: true);
        dry.Groups.Should().HaveCount(3);
        dry.RetailProfiles.Should().Be(1);
        await using (var db = factory.CreateDbContext())
            (await db.BuyerOrganizations.CountAsync()).Should().Be(0, "a dry run writes nothing");

        var report = await backfill.RunAsync(Tenant, dryRun: false);

        var tamAn = report.Groups.Single(g => g.Key == "0109973247");
        tamAn.UserIds.Should().Equal("an-1", "an-2");
        tamAn.AdminUserId.Should().Be("an-1");
        tamAn.Status.Should().Be("active", "it has a tax code and a company address");
        tamAn.PriceTier.Should().Be("distributor");
        report.TierRaised.Should().ContainSingle(g => g.Key == "0109973247", "an-1 had wholesale");
        report.Groups.Single(g => g.Key == "0109973247-001").UserIds.Should().Equal("branch-1");
        var misa = report.Groups.Single(g => g.MatchedBy == "name");
        misa.Key.Should().Be("misa");
        misa.UserIds.Should().Equal("misa-1", "misa-2");
        misa.Status.Should().Be("pending");
        report.NeedsReview.Should().ContainSingle();
        report.OrdersAssigned.Should().Be(1);

        var tamAnId = (await organizations.ListMembershipsOfUserAsync(Tenant, "an-2")).Single().OrganizationId;
        (await organizations.GetAsync(tamAnId, Tenant))!.Status.Should().Be("active");
        (await organizations.ListAddressesAsync(tamAnId, Tenant, false)).Should().ContainSingle(a => a.Kind == "billing" && a.Line == "Số 60 LK5, Hà Nội");
        (await organizations.ListMembersAsync(tamAnId, Tenant)).Single(m => m.UserId == "an-1").Role.Should().Be("admin");
        (await organizations.ListMembershipsOfUserAsync(Tenant, "retail-1")).Should().BeEmpty();
        await using (var db = factory.CreateDbContext())
            (await db.Orders.SingleAsync()).OrganizationId.Should().Be(tamAnId);

        var again = await backfill.RunAsync(Tenant, dryRun: false);
        again.Groups.Should().BeEmpty("everyone with a company is already a member");
        again.AlreadyMembers.Should().Be(5);
        await using (var db = factory.CreateDbContext())
            (await db.BuyerOrganizations.CountAsync()).Should().Be(3);
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
