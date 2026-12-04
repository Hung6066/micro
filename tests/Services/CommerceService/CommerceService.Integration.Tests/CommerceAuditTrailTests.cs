using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceAuditTrailTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("commerceaudit")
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
    public async Task Price_changes_are_recorded_with_actor_and_old_and_new_values()
    {
        var catalog = new PostgresCommerceCatalogPersistence(factory);
        var product = new CommerceProductSnapshot(Guid.NewGuid(), "tenant-a", "FG-MANGO", "Mango", "", 120_000m, 100_000m, 1, false, false);

        using (CommerceAuditContext.Begin("operator-1", "corr-1"))
        {
            await catalog.SaveProductsAsync([product]);
            await catalog.SaveProductsAsync([product with { UnitPrice = 125_000m }]);
            await catalog.SaveProductsAsync([product with { UnitPrice = 125_000m }]); // no change, no row
        }

        await using var db = factory.CreateDbContext();
        var rows = await db.AuditEvents.Where(x => x.TenantKey == "tenant-a").OrderBy(x => x.ChainSequence).ToListAsync();
        rows.Select(x => x.Action).Should().Equal("product.created", "product.updated");
        rows[1].Actor.Should().Be("operator-1");
        rows[1].CorrelationId.Should().Be("corr-1");
        rows[1].Changes.Should().Contain("\"property\":\"unitPrice\"").And.Contain("120000").And.Contain("125000");
        rows[1].PreviousHash.Should().Be(rows[0].Hash);
    }

    [Fact]
    public async Task Order_placement_and_status_changes_form_a_verifiable_chain()
    {
        var orders = new PostgresCommerceOrderPersistence(factory);
        var orderId = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(orderId, "tenant-b", "buyer-b", "pending", 10m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "P", 1, 10m)]);
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(
            Guid.NewGuid(), 1, order.CreatedAt, orderId, "tenant-b", "buyer-b", 10m, [new CommerceOrderLineV1("SKU", "SKU", 1, 10m)]));
        using (CommerceAuditContext.Begin("operator-2", null))
            await orders.UpdateOrderStatusAsync(orderId, "tenant-b", "confirmed", "pending", "operator-2");

        var reader = new CommerceAuditReader(factory);
        var (items, total) = await reader.ListAsync("tenant-b", "order", orderId.ToString("D"), null, null, null, 1, 50, default);

        total.Should().Be(2);
        items.Select(x => x.Action).Should().Equal("order.status_changed", "order.placed");
        items[0].Actor.Should().Be("operator-2");
        items[1].Actor.Should().Be(CommerceAuditContext.SystemActor);
        (await reader.VerifyAsync("tenant-b", default)).Should().Be(new CommerceAuditVerification(true, 2, null, null));
        (await reader.VerifyAsync("tenant-other", default)).Valid.Should().BeTrue();
    }

    [Fact]
    public async Task The_database_refuses_to_rewrite_or_delete_audit_rows()
    {
        var catalog = new PostgresCommerceCatalogPersistence(factory);
        await catalog.SaveProductsAsync([new CommerceProductSnapshot(Guid.NewGuid(), "tenant-c", "SKU", "P", "", 1m, 1m, 1, false, false)]);

        await using var db = factory.CreateDbContext();
        var update = () => db.Database.ExecuteSqlRawAsync("UPDATE commerce_audit_events SET \"Actor\" = 'someone-else'");
        var delete = () => db.Database.ExecuteSqlRawAsync("DELETE FROM commerce_audit_events");

        (await update.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
        (await delete.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
    }

    [Fact]
    public async Task Rfq_response_records_the_operator_who_answered()
    {
        var rfqs = new PostgresCommerceRfqPersistence(factory);
        var rfq = new CommerceRfqSnapshot(Guid.NewGuid(), "tenant-d", "buyer-d", "submitted", "need 100 kg", null, null,
            DateTimeOffset.UtcNow, null, [new CommerceRfqLineSnapshot(Guid.NewGuid(), 100, null)]);
        await rfqs.SaveRfqAsync(rfq);

        using (CommerceAuditContext.Begin("operator-3", null))
            (await rfqs.UpdateRfqAsync(rfq.Id, "tenant-d", "quoted", 9_000_000m, "valid 7 days")).Should().NotBeNull();

        await using var db = factory.CreateDbContext();
        (await db.Rfqs.SingleAsync(x => x.Id == rfq.Id)).RespondedBy.Should().Be("operator-3");
        var row = await db.AuditEvents.SingleAsync(x => x.TenantKey == "tenant-d");
        row.Action.Should().Be("rfq.responded");
        row.Changes.Should().Contain("9000000");
    }

    [Fact]
    public async Task Buyer_accepts_an_open_quote_but_not_an_expired_or_foreign_one()
    {
        var rfqs = new PostgresCommerceRfqPersistence(factory);
        var workflow = new His.Hope.CommerceService.Application.Customer.CommerceRfqWorkflow(rfqs, new PostgresCommerceCatalogPersistence(factory));
        async Task<CommerceRfqSnapshot> Quoted(DateTimeOffset validUntil)
        {
            var rfq = new CommerceRfqSnapshot(Guid.NewGuid(), "tenant-q", "buyer-q", "submitted", "100 kg", null, null,
                DateTimeOffset.UtcNow, null, [new CommerceRfqLineSnapshot(Guid.NewGuid(), 100, null)]);
            await rfqs.SaveRfqAsync(rfq);
            (await workflow.RespondAsync(rfq.Id, "tenant-q", "quoted", 5_000_000m, "", validUntil)).Should().NotBeNull();
            return rfq;
        }

        var open = await Quoted(DateTimeOffset.UtcNow.AddDays(3));
        (await workflow.DecideAsync(open.Id, "tenant-q", "buyer-other", "accept")).Should().BeNull("only the buyer who asked can answer");
        var accepted = await workflow.DecideAsync(open.Id, "tenant-q", "buyer-q", "accept");
        accepted!.Status.Should().Be("accepted");
        accepted.ValidUntil.Should().NotBeNull();
        (await workflow.DecideAsync(open.Id, "tenant-q", "buyer-q", "reject")).Should().BeNull("an answered quote is closed to new decisions");

        var expired = await Quoted(DateTimeOffset.UtcNow.AddSeconds(1));
        await Task.Delay(1500);
        (await workflow.DecideAsync(expired.Id, "tenant-q", "buyer-q", "accept")).Should().BeNull();
        (await workflow.DecideAsync(expired.Id, "tenant-q", "buyer-q", "reject"))!.Status.Should().Be("rejected");

        await using var db = factory.CreateDbContext();
        (await db.AuditEvents.CountAsync(x => x.TenantKey == "tenant-q" && x.Action == "rfq.accepted")).Should().Be(1);
        (await new CommerceAuditReader(factory).VerifyAsync("tenant-q", default)).Valid.Should().BeTrue();
    }

    [Fact]
    public async Task A_quote_without_a_validity_date_gets_fourteen_days()
    {
        var rfqs = new PostgresCommerceRfqPersistence(factory);
        var workflow = new His.Hope.CommerceService.Application.Customer.CommerceRfqWorkflow(rfqs, new PostgresCommerceCatalogPersistence(factory));
        var rfq = new CommerceRfqSnapshot(Guid.NewGuid(), "tenant-v", "buyer-v", "submitted", "x", null, null,
            DateTimeOffset.UtcNow, null, [new CommerceRfqLineSnapshot(Guid.NewGuid(), 1, null)]);
        await rfqs.SaveRfqAsync(rfq);

        await workflow.RespondAsync(rfq.Id, "tenant-v", "quoted", 1m, "", validUntil: null);

        (await rfqs.GetRfqAsync(rfq.Id, "tenant-v"))!.ValidUntil.Should()
            .BeCloseTo(DateTimeOffset.UtcNow.AddDays(14), TimeSpan.FromMinutes(1));
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);

        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
