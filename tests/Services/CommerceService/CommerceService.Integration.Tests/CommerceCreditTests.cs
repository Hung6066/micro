using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceCreditTests : IAsyncLifetime
{
    private const string Tenant = "tenant-cr";
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commercecredit").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();

    private Factory factory = null!;
    private PostgresCommerceOrderPersistence orders = null!;
    private PostgresCommerceOrganizationPersistence organizations = null!;
    private CommerceReceivablesStore receivables = null!;
    private PostgresCommerceOrderApprovalPersistence approvals = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new Factory(container.GetConnectionString());
        await using (var db = factory.CreateDbContext()) await db.Database.MigrateAsync();
        orders = new PostgresCommerceOrderPersistence(factory);
        organizations = new PostgresCommerceOrganizationPersistence(factory);
        receivables = new CommerceReceivablesStore(factory);
        approvals = new PostgresCommerceOrderApprovalPersistence(factory);
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    private async Task<Guid> OrganizationAsync(string terms, decimal? limit) =>
        (await organizations.CreateAsync(new BuyerOrganizationSnapshot(Guid.Empty, Tenant, "KH-" + Guid.NewGuid().ToString("N")[..8], "Credit Co", "",
            "active", "standard", terms, limit, "VND", null, null, "", default, default)))!.Id;

    [Fact]
    public async Task A_bank_statement_records_each_matched_payment_once()
    {
        var created = await organizations.CreateAsync(new BuyerOrganizationSnapshot(Guid.Empty, Tenant, "BANKCO", "Bank Co", "0312345678",
            "active", "standard", "net30", 100_000_000m, "VND", null, null, "", default, default));
        var import = new CommerceBankStatementImport(factory, receivables);
        BankStatementLine[] lines =
        [
            new("FT001", DateTimeOffset.UtcNow, 5_000_000m, "CTY BANK CO MST 0312345678 TT CONG NO"),
            new("FT002", DateTimeOffset.UtcNow, 2_000_000m, "khach le chuyen tien"),
            new("FT003", DateTimeOffset.UtcNow, -300_000m, "phi ngan hang"),
        ];

        var dry = await import.ImportAsync(Tenant, lines, dryRun: true, default);
        dry.Matched.Should().Be(1);
        dry.Unmatched.Should().Be(1);
        dry.Skipped.Should().Be(1);
        (await receivables.PositionAsync(Tenant, created!.Id))!.Balance.Should().Be(0m);

        var real = await import.ImportAsync(Tenant, lines, dryRun: false, default);
        real.Recorded.Should().Be(1);
        real.Lines[0].OrganizationId.Should().Be(created.Id);
        (await receivables.PositionAsync(Tenant, created.Id))!.Balance.Should().Be(-5_000_000m);

        var again = await import.ImportAsync(Tenant, lines, dryRun: false, default);
        again.Recorded.Should().Be(0);
        again.AlreadyRecorded.Should().Be(1);
        (await receivables.PositionAsync(Tenant, created.Id))!.Balance.Should().Be(-5_000_000m);
    }

    private async Task<CommerceOrderView> PlaceAsync(Guid organizationId, decimal total)
    {
        var id = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(id, Tenant, "buyer-1", "pending", total, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "SKU", "P", 1, total)], OrganizationId: organizationId);
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, id, Tenant, "buyer-1", total,
            [new CommerceOrderLineV1("SKU", "SKU", 1, total)]));
        return (await orders.GetOrderAsync(id, Tenant))!;
    }

    private async Task<int> PlacedEventsAsync(Guid orderId)
    {
        await using var db = factory.CreateDbContext();
        return await db.OutboxMessages.CountAsync(x => x.Type == CommerceMessagingContract.OrderPlacedRoutingKey && x.Content.Contains(orderId.ToString("D")));
    }

    [Fact]
    public async Task Orders_over_the_limit_wait_for_a_credit_review_and_payments_restore_credit()
    {
        var org = await OrganizationAsync("net30", 10_000m);

        var first = await PlaceAsync(org, 6_000m);
        first.Status.Should().Be("pending");
        (await orders.UpdateOrderStatusAsync(first.Id, Tenant, "confirmed", "pending")).Should().NotBeNull();
        (await orders.UpdateOrderStatusAsync(first.Id, Tenant, "shipped", "confirmed")).Should().NotBeNull();
        var position = (await receivables.PositionAsync(Tenant, org))!;
        position.Balance.Should().Be(6_000m, "the shipped order became an invoice");
        position.UninvoicedOrders.Should().Be(0);

        var second = await PlaceAsync(org, 5_000m);
        second.Status.Should().Be("credit_review", "6,000 owed + 5,000 > 10,000");
        (await PlacedEventsAsync(second.Id)).Should().Be(0);

        await receivables.RecordAsync(Tenant, org, CommerceReceivableKinds.Payment, -6_000m, "UNC-0001", "chuyển khoản", "operator", DateTimeOffset.UtcNow);
        await receivables.RecordAsync(Tenant, org, CommerceReceivableKinds.Payment, -6_000m, "UNC-0001", "lặp lại", "operator", DateTimeOffset.UtcNow);
        position = (await receivables.PositionAsync(Tenant, org))!;
        position.Balance.Should().Be(0m, "the same bank reference is recorded once");
        position.Exposure.Should().Be(5_000m, "the order under review still counts");

        var approved = await approvals.DecideCreditReviewAsync(second.Id, Tenant, approve: true, "đã thanh toán", DateTimeOffset.UtcNow);
        approved!.Status.Should().Be("pending");
        (await PlacedEventsAsync(second.Id)).Should().Be(1);
        (await approvals.DecideCreditReviewAsync(second.Id, Tenant, approve: true, "again", DateTimeOffset.UtcNow)).Should().BeNull();
    }

    [Fact]
    public async Task Anything_overdue_sends_new_orders_to_review_and_prepaid_companies_are_never_held()
    {
        var net = await OrganizationAsync("net15", 1_000_000m);
        await using (var db = factory.CreateDbContext())
        {
            db.ReceivableEntries.Add(new CommerceReceivableEntryEntity
            {
                Id = Guid.NewGuid(), TenantKey = Tenant, OrganizationId = net, Kind = CommerceReceivableKinds.Adjustment, Reference = "MISA-opening",
                Amount = 100m, OccurredAt = DateTimeOffset.UtcNow.AddDays(-40), DueAt = DateTimeOffset.UtcNow.AddDays(-25), Source = "accounting_sync",
            });
            await db.SaveChangesAsync();
        }
        (await receivables.PositionAsync(Tenant, net))!.Aging["1-30"].Should().Be(100m);
        (await PlaceAsync(net, 10m)).Status.Should().Be("credit_review");

        var prepaid = await OrganizationAsync("prepaid", null);
        (await PlaceAsync(prepaid, 50_000_000m)).Status.Should().Be("pending");
    }

    [Fact]
    public async Task The_ledger_is_append_only()
    {
        var org = await OrganizationAsync("net30", 5_000m);
        await receivables.RecordAsync(Tenant, org, CommerceReceivableKinds.Adjustment, 10m, "", "opening", "operator", DateTimeOffset.UtcNow);
        await using var db = factory.CreateDbContext();
        var rewrite = () => db.Database.ExecuteSqlRawAsync("UPDATE commerce_receivable_entries SET \"Amount\" = 0");
        (await rewrite.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}

public sealed class CommerceAccountingExportTests : IAsyncLifetime
{
    private const string Tenant = "tenant-ex";
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commerceexport").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();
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
    public async Task Exports_customers_sales_lines_with_vat_and_receipts_for_misa()
    {
        var organizations = new PostgresCommerceOrganizationPersistence(factory);
        var org = (await organizations.CreateAsync(new BuyerOrganizationSnapshot(Guid.Empty, Tenant, "KH-1", "CÔNG TY TNHH TÂM AN, CN HN", "0109973247",
            "active", "standard", "net30", 100_000_000m, "VND", null, null, "0109973247", default, default)))!;
        await organizations.UpsertAddressAsync(new BuyerAddressSnapshot(Guid.Empty, Tenant, org.Id, "billing", "HQ", "", "", "Số 60 LK5", "Đại Thanh", "Hà Nội", true, true));
        var orders = new PostgresCommerceOrderPersistence(factory);
        var id = Guid.NewGuid();
        var order = new CommerceOrderSnapshot(id, Tenant, "buyer-1", "pending", 1_080_000m, DateTimeOffset.UtcNow,
            [new CommerceOrderLineSnapshot(Guid.NewGuid(), "FX-MANGO", "Xoài sấy", 10, 54_000m, "bag"), new CommerceOrderLineSnapshot(Guid.NewGuid(), "FX-PINE", "Thơm sấy", 10, 54_000m, "bag")],
            "VND", 0.08m, 80_000m, new CommerceOrderPurchaseDetails("PO-77", "", ""), org.Id);
        await orders.SaveOrderAndOutboxAsync(order, new CommerceOrderPlacedV1(Guid.NewGuid(), 1, order.CreatedAt, id, Tenant, "buyer-1", order.TotalAmount, []));
        await orders.UpdateOrderStatusAsync(id, Tenant, "confirmed", "pending");
        await orders.UpdateOrderStatusAsync(id, Tenant, "shipped", "confirmed");
        await new CommerceReceivablesStore(factory).RecordAsync(Tenant, org.Id, CommerceReceivableKinds.Payment, -1_080_000m, "UNC-9", "=thu tiền", "operator", DateTimeOffset.UtcNow);

        var export = new CommerceAccountingExport(factory);
        var from = DateTimeOffset.UtcNow.AddDays(-1);
        var to = DateTimeOffset.UtcNow.AddDays(1);
        var customers = await export.ExportAsync(Tenant, "customers", from, to);
        var sales = await export.ExportAsync(Tenant, "sales", from, to);
        var receipts = await export.ExportAsync(Tenant, "receipts", from, to);

        customers.Should().StartWith("﻿").And.Contain("0109973247,\"CÔNG TY TNHH TÂM AN, CN HN\",0109973247,\"Số 60 LK5, Đại Thanh, Hà Nội\",net30,30,100000000,active");
        var saleRows = sales.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
        saleRows.Should().HaveCount(2);
        saleRows.Should().OnlyContain(row => row.Contains("Bán hàng theo PO PO-77") && row.Contains(",8,"));
        // Field 14: the quoted company name holds one comma, so a plain split shifts by one.
        saleRows.Select(row => decimal.Parse(row.Split(',')[14], System.Globalization.CultureInfo.InvariantCulture)).Sum().Should().Be(80_000m, "line VAT adds up to the order VAT");
        receipts.Should().Contain("UNC-9").And.Contain("1080000").And.Contain("'=thu tiền", "a leading = is neutralised");
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}
