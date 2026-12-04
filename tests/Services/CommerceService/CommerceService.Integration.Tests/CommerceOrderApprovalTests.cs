using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceApprovalRulesTests
{
    private static BuyerOrganizationSnapshot Org(decimal? first, decimal? second) =>
        new(Guid.NewGuid(), "t", "KH", "Org", "", "active", "standard", "prepaid", null, "VND", first, second, "", default, default);

    [Theory]
    [InlineData(1_000, null, null, null, 0)]
    [InlineData(1_000, 5_000, null, null, 0)]
    [InlineData(6_000, 5_000, null, null, 1)]
    [InlineData(6_000, 5_000, 10_000, null, 1)]
    [InlineData(12_000, 5_000, 10_000, null, 2)]
    [InlineData(3_000, null, null, 2_000, 1)] // above the buyer's own spending limit
    public void Required_approvals(int total, int? first, int? second, int? spendingLimit, int expected)
    {
        CommerceApprovalRules.RequiredApprovals(total, Org((decimal?)first, (decimal?)second), (decimal?)spendingLimit).Should().Be(expected);
    }

    [Fact]
    public void Operators_cannot_approve_on_the_buyers_behalf()
    {
        CommerceOrderStatusPolicy.CanOperatorTransition("pending_approval", "pending").Should().BeFalse();
        CommerceOrderStatusPolicy.CanOperatorTransition("pending_approval", "cancelled").Should().BeTrue();
        CommerceOrderStatusPolicy.CanOperatorTransition("pending", "confirmed").Should().BeTrue();
    }
}

public sealed class CommerceOrderApprovalTests : IAsyncLifetime
{
    private const string Tenant = "tenant-ap";
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commerceapproval").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();

    private Factory factory = null!;
    private PostgresCommerceOrderPersistence orders = null!;
    private PostgresCommerceOrderApprovalPersistence approvals = null!;
    private Guid organizationId;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new Factory(container.GetConnectionString());
        await using (var db = factory.CreateDbContext()) await db.Database.MigrateAsync();
        orders = new PostgresCommerceOrderPersistence(factory);
        approvals = new PostgresCommerceOrderApprovalPersistence(factory);
        organizationId = (await new PostgresCommerceOrganizationPersistence(factory).CreateAsync(new BuyerOrganizationSnapshot(
            Guid.Empty, Tenant, "KH-AP", "Approvals Co", "", "active", "standard", "prepaid", null, "VND", 5_000m, 10_000m, "", default, default)))!.Id;
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    private async Task<Guid> PlaceAsync(int requiredApprovals, DateTimeOffset? createdAt = null)
    {
        var id = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(id, Tenant, "purchaser-1", requiredApprovals > 0 ? "pending_approval" : "pending", 12_000m,
            createdAt ?? DateTimeOffset.UtcNow, [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "P", 3, 4_000m)],
            OrganizationId: organizationId, RequiredApprovals: requiredApprovals);
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, id, Tenant, "purchaser-1", 12_000m,
            [new CommerceOrderLineV1("SKU", "SKU", 3, 4_000m)]));
        return id;
    }

    private async Task<int> PlacedEventsAsync(Guid orderId)
    {
        await using var db = factory.CreateDbContext();
        return await db.OutboxMessages.CountAsync(x => x.Type == CommerceMessagingContract.OrderPlacedRoutingKey && x.Content.Contains(orderId.ToString("D")));
    }

    [Fact]
    public async Task Two_level_approval_places_the_order_once_after_the_second_approver()
    {
        var orderId = await PlaceAsync(requiredApprovals: 2);
        (await PlacedEventsAsync(orderId)).Should().Be(0, "nothing is published while waiting for approval");

        (await approvals.DecideAsync(orderId, Tenant, organizationId, "purchaser-1", true, "", DateTimeOffset.UtcNow)).Outcome.Should().Be(CommerceApprovalOutcome.OwnOrder);
        (await approvals.DecideAsync(orderId, Tenant, organizationId, "approver-1", true, "ok", DateTimeOffset.UtcNow)).Outcome.Should().Be(CommerceApprovalOutcome.Recorded);
        (await approvals.DecideAsync(orderId, Tenant, organizationId, "approver-1", true, "again", DateTimeOffset.UtcNow)).Outcome.Should().Be(CommerceApprovalOutcome.AlreadyDecided);
        (await PlacedEventsAsync(orderId)).Should().Be(0);

        var (outcome, order) = await approvals.DecideAsync(orderId, Tenant, organizationId, "approver-2", true, "", DateTimeOffset.UtcNow);

        outcome.Should().Be(CommerceApprovalOutcome.Placed);
        order!.Status.Should().Be("pending");
        order.ApprovalStatus.Should().Be("approved");
        (await PlacedEventsAsync(orderId)).Should().Be(1);
        (await approvals.DecideAsync(orderId, Tenant, organizationId, "approver-3", true, "", DateTimeOffset.UtcNow)).Outcome.Should().Be(CommerceApprovalOutcome.NotPending);
        (await approvals.GetDecisionsAsync(orderId, Tenant)).Select(d => d.ApproverUserId).Should().Equal("approver-1", "approver-2");
    }

    [Fact]
    public async Task A_rejection_cancels_without_publishing()
    {
        var orderId = await PlaceAsync(requiredApprovals: 1);
        var (outcome, order) = await approvals.DecideAsync(orderId, Tenant, organizationId, "approver-1", false, "over budget", DateTimeOffset.UtcNow);

        outcome.Should().Be(CommerceApprovalOutcome.Rejected);
        order!.Status.Should().Be("cancelled");
        (await PlacedEventsAsync(orderId)).Should().Be(0);
    }

    [Fact]
    public async Task An_expired_wait_cancels_and_another_company_cannot_decide()
    {
        var old = await PlaceAsync(requiredApprovals: 1, createdAt: DateTimeOffset.UtcNow.AddDays(-8));
        (await approvals.DecideAsync(old, Tenant, Guid.NewGuid(), "approver-1", true, "", DateTimeOffset.UtcNow)).Outcome.Should().Be(CommerceApprovalOutcome.NotFound);
        (await approvals.DecideAsync(old, Tenant, organizationId, "approver-1", true, "", DateTimeOffset.UtcNow)).Outcome.Should().Be(CommerceApprovalOutcome.Expired);
        (await orders.GetOrderAsync(old, Tenant))!.Status.Should().Be("cancelled");
    }

    [Fact]
    public async Task Orders_without_approval_are_published_at_once()
    {
        var orderId = await PlaceAsync(requiredApprovals: 0);
        (await PlacedEventsAsync(orderId)).Should().Be(1);
    }

    [Fact]
    public async Task Approvers_are_notified_and_overdue_orders_are_cancelled_in_the_background()
    {
        var store = new PostgresCommerceOrganizationPersistence(factory);
        await store.UpsertMemberAsync(organizationId, Tenant, "approver-9", "approver", null);
        var waiting = await PlaceAsync(requiredApprovals: 1);
        var overdue = await PlaceAsync(requiredApprovals: 1, createdAt: DateTimeOffset.UtcNow.AddDays(-9));

        await using (var db = factory.CreateDbContext())
            (await db.Notifications.CountAsync(x => x.UserId == "approver-9" && x.Message.Contains(waiting.ToString("D")))).Should().Be(1);

        (await approvals.ExpireOverdueAsync(DateTimeOffset.UtcNow, tenantKeys: ["another-tenant"])).Should().Be(0, "only the listed tenants are scanned");
        (await approvals.ExpireOverdueAsync(DateTimeOffset.UtcNow, tenantKeys: [Tenant])).Should().BeGreaterThanOrEqualTo(1);
        (await approvals.ExpireOverdueAsync(DateTimeOffset.UtcNow)).Should().Be(0, "a second run finds nothing left");

        (await orders.GetOrderAsync(overdue, Tenant))!.Status.Should().Be("cancelled");
        (await orders.GetOrderAsync(waiting, Tenant))!.Status.Should().Be("pending_approval");
        await using (var db = factory.CreateDbContext())
            (await db.Notifications.CountAsync(x => x.UserId == "purchaser-1" && x.Title == "Đơn hết hạn duyệt")).Should().BeGreaterThanOrEqualTo(1);
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
