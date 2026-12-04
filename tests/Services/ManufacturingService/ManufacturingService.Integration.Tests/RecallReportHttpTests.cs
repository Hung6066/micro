using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Contracts.Commerce;
using His.Hope.Contracts.Manufacturing;
using His.Hope.SharedKernel.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Xunit;

/// <summary>
/// Plan item 2.3: recall report (one step back, one step forward, customer orders), its CSV export,
/// and mock recall drills, over HTTP against a migrated PostgreSQL database.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class RecallReportHttpTests(RecallReportHttpFixture fixture) : IClassFixture<RecallReportHttpFixture>
{
    private const string TenantA = "recall-tenant-a";
    private const string TenantB = "recall-tenant-b";
    private const string Base = "/api/v1/manufacturing";
    private static readonly string Inspect = HisHopePermissions.Manufacturing.QualityInspect;
    private static readonly string Approve = HisHopePermissions.Manufacturing.QualityApprove;

    [Fact]
    public async Task Report_from_a_raw_material_lot_shows_the_supplier_the_batch_the_output_lot_and_the_customer_order()
    {
        var chain = await fixture.SeedChainAsync(TenantA);

        var response = await fixture.SendAsync(HttpMethod.Get, $"{Base}/lots/{chain.RawLotId}/recall-report", TenantA, "qa-reader", Inspect);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var report = await response.Content.ReadFromJsonAsync<RecallReportDto>(Json);

        report!.TenantKey.Should().Be(TenantA);
        report.GeneratedBy.Should().Be("qa-reader");
        report.GeneratedAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        report.Lot.LotCode.Should().Be(chain.RawLotCode);
        report.Lot.Sku.Should().Be(chain.RawSku);
        report.Lot.Disposition.Should().Be("Released");

        // One step back: who supplied the raw lot, on which purchase order and receipt.
        var receipt = report.OneStepBack.SupplierReceipts.Should().ContainSingle().Subject;
        receipt.LotId.Should().Be(chain.RawLotId);
        receipt.SupplierCode.Should().Be(chain.SupplierCode);
        receipt.SupplierName.Should().Be("Hợp tác xã Xoài Đồng Tháp");
        receipt.PurchaseOrderNumber.Should().Be(chain.PurchaseOrderNumber);
        receipt.ReceiptNumber.Should().Be(chain.ReceiptNumber);
        receipt.SupplierLotCode.Should().Be(chain.SupplierLotCode);
        report.OneStepBack.InputLots.Should().BeEmpty("a received lot has no input lots");

        // One step forward: the batch that consumed it and the finished-goods lot it went into.
        var output = report.OneStepForward.OutputLots.Should().ContainSingle().Subject;
        output.LotId.Should().Be(chain.FinishedLotId);
        output.QuantityFromStartingLot.Should().Be(40m);
        output.BatchNumber.Should().Be(chain.BatchNumber);
        var batch = report.OneStepForward.ProductionBatches.Should().ContainSingle().Subject;
        batch.BatchNumber.Should().Be(chain.BatchNumber);
        batch.ProductionOrderNumber.Should().Be(chain.ProductionOrderNumber);
        batch.QuantityConsumed.Should().Be(40m);
        batch.OutputLotCode.Should().Be(chain.FinishedLotCode);

        // The finished goods went to a commerce order.
        var order = report.CustomerOrders.Should().ContainSingle().Subject;
        order.SalesOrderId.Should().Be(chain.SalesOrderId);
        order.CustomerId.Should().Be(chain.BuyerUserId);
        order.LotCode.Should().Be(chain.FinishedLotCode);
        order.Relation.Should().Be("downstream");
        order.Quantity.Should().Be(12m);

        report.DownstreamImpact.Select(x => x.LotId).Should().BeEquivalentTo([chain.RawLotId, chain.FinishedLotId]);
        report.Totals.Should().BeEquivalentTo(new RecallReportTotalsDto("kg", 100m, 40m, 60m, 0m, 0, 1, 1, 1, 1));
    }

    [Fact]
    public async Task Report_from_a_finished_lot_shows_the_producing_batch_its_inputs_their_supplier_and_the_order()
    {
        var chain = await fixture.SeedChainAsync(TenantA);

        var report = await fixture.GetJsonAsync<RecallReportDto>($"{Base}/lots/{chain.FinishedLotId}/recall-report", TenantA, "qa-reader", Inspect);

        var run = report.OneStepBack.ProducedBy.Should().ContainSingle().Subject;
        run.BatchNumber.Should().Be(chain.BatchNumber);
        run.ProductionOrderNumber.Should().Be(chain.ProductionOrderNumber);
        var input = report.OneStepBack.InputLots.Should().ContainSingle().Subject;
        input.LotCode.Should().Be(chain.RawLotCode);
        input.QuantityUsed.Should().Be(40m);
        report.OneStepBack.SupplierReceipts.Should().ContainSingle(x => x.LotId == chain.RawLotId && x.SupplierCode == chain.SupplierCode);
        report.OneStepForward.OutputLots.Should().BeEmpty();
        report.CustomerOrders.Should().ContainSingle(x => x.SalesOrderId == chain.SalesOrderId && x.Relation == "starting" && x.CustomerId == chain.BuyerUserId);
        report.Totals.QuantityInStock.Should().Be(30m);
        report.Totals.QuantityProduced.Should().Be(30m);
        report.Totals.QuantityAllocated.Should().Be(12m);
    }

    [Fact]
    public async Task Shipped_order_appears_in_the_shipped_section_of_the_finished_and_raw_lot_reports_and_the_csv()
    {
        var chain = await fixture.SeedChainAsync(TenantA);
        var finishedSku = "FG-MANGO-" + chain.FinishedLotCode["LOT-FG-".Length..];
        var shippedAt = DateTimeOffset.UtcNow.AddHours(-2);
        var shipped = new CommerceOrderShippedV1(
            Guid.NewGuid(), 1, shippedAt, chain.SalesOrderId, TenantA, chain.SalesOrderId.ToString("N")[..8].ToUpperInvariant(),
            "c0ffee00-0000-0000-0000-000000000001", "Công ty TNHH Bách Hóa Xanh", chain.BuyerUserId, null,
            "12 Nguyễn Huệ, Quận 1, TP.HCM", shippedAt, [new CommerceOrderShippedLineV1(finishedSku, 12, "kg")]);

        (await fixture.RecordShipmentAsync(shipped)).Should().Be(1);
        // Redelivery, and a second event for the same order, change nothing.
        (await fixture.RecordShipmentAsync(shipped)).Should().Be(0);
        (await fixture.RecordShipmentAsync(shipped with { EventId = Guid.NewGuid() })).Should().Be(0);

        var finished = await fixture.GetJsonAsync<RecallReportDto>($"{Base}/lots/{chain.FinishedLotId}/recall-report", TenantA, "qa-reader", Inspect);
        var shipment = finished.Shipments.Should().ContainSingle().Subject;
        shipment.SalesOrderId.Should().Be(chain.SalesOrderId);
        shipment.OrderNumber.Should().Be(shipped.OrderNumber);
        shipment.CustomerId.Should().Be(shipped.CustomerId);
        shipment.CustomerName.Should().Be("Công ty TNHH Bách Hóa Xanh");
        shipment.ShipTo.Should().Be("12 Nguyễn Huệ, Quận 1, TP.HCM");
        shipment.ShippedAt.Should().BeCloseTo(shippedAt, TimeSpan.FromMilliseconds(1));
        shipment.LotCode.Should().Be(chain.FinishedLotCode);
        shipment.Relation.Should().Be("starting");
        shipment.Quantity.Should().Be(12m);
        shipment.Uom.Should().Be("kg");
        finished.Totals.QuantityProduced.Should().Be(30m);
        finished.Totals.QuantityShipped.Should().Be(12m);
        // Shipping deducted the stock once (despite the redeliveries) and consumed the reservation.
        finished.Lot.QuantityOnHand.Should().Be(18m);
        finished.Totals.QuantityInStock.Should().Be(18m);
        finished.Totals.QuantityAllocated.Should().Be(0m, "the shipped reservation is no longer an open allocation");
        finished.CustomerOrders.Should().ContainSingle(x => x.SalesOrderId == chain.SalesOrderId).Which.ReservationStatus.Should().Be("Consumed");
        await fixture.ExecuteAsync(TenantA, async db =>
        {
            var ships = await db.InventoryTransactions.Where(x => x.LotId == chain.FinishedLotId && x.TransactionType == "Ship").ToListAsync();
            ships.Should().ContainSingle().Which.Quantity.Should().Be(12m);
            ships[0].TenantKey.Should().Be(TenantA);
        });
        finished.Totals.ShippedOrderCount.Should().Be(1);
        finished.Totals.ShippedCustomerCount.Should().Be(1);

        // From the raw material the same delivery is downstream; none of the raw lot itself was shipped.
        var raw = await fixture.GetJsonAsync<RecallReportDto>($"{Base}/lots/{chain.RawLotId}/recall-report", TenantA, "qa-reader", Inspect);
        raw.Shipments.Should().ContainSingle().Which.Relation.Should().Be("downstream");
        raw.Totals.QuantityShipped.Should().Be(0m);
        raw.Totals.ShippedCustomerCount.Should().Be(1);

        var csv = await fixture.SendAsync(HttpMethod.Get, $"{Base}/lots/{chain.RawLotId}/recall-report.csv", TenantA, "qa-reader", Inspect);
        var text = Encoding.UTF8.GetString(await csv.Content.ReadAsByteArrayAsync());
        text.Should().Contain("Đã giao cho khách hàng (Shipped to customers)");
        text.Should().Contain("Công ty TNHH Bách Hóa Xanh");
        text.Should().Contain(shipped.OrderNumber);

        // Another tenant sees none of it.
        var chainB = await fixture.SeedChainAsync(TenantB);
        var reportB = await fixture.GetJsonAsync<RecallReportDto>($"{Base}/lots/{chainB.FinishedLotId}/recall-report", TenantB, "other-qa", Inspect);
        reportB.Shipments.Should().BeEmpty();
        reportB.Totals.QuantityShipped.Should().Be(0m);
    }

    [Fact]
    public async Task Csv_export_is_utf8_with_bom_and_starts_with_the_lot_user_and_time_header()
    {
        var chain = await fixture.SeedChainAsync(TenantA);

        var response = await fixture.SendAsync(HttpMethod.Get, $"{Base}/lots/{chain.RawLotId}/recall-report.csv", TenantA, "qa-kiem-tra", Inspect);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        response.Content.Headers.ContentDisposition!.FileName.Should().Contain(chain.RawLotCode);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);

        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        var lines = text.Split("\r\n");
        lines[0].Should().StartWith("Báo cáo truy xuất thu hồi lô");
        lines[1].Should().Be($"Lô (Lot),{chain.RawLotCode}");
        lines.Should().Contain("Người tạo báo cáo (Generated by),qa-kiem-tra");
        lines.Should().Contain(l => l.StartsWith("Thời điểm tạo UTC (Generated at)," + DateTime.UtcNow.ToString("yyyy-MM-dd")));
        text.Should().Contain("Hợp tác xã Xoài Đồng Tháp");
        text.Should().Contain(chain.PurchaseOrderNumber);
        text.Should().Contain(chain.FinishedLotCode);
        text.Should().Contain(chain.BuyerUserId);
    }

    [Fact]
    public async Task Drill_records_the_signed_in_users_and_the_server_computed_elapsed_time()
    {
        var chain = await fixture.SeedChainAsync(TenantA);

        // Any "who" in the body is ignored: the drill is started by the signed-in user.
        var start = await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills", TenantA, "qa-lead", Approve,
            new { lotId = chain.FinishedLotId, scenario = "Khiếu nại dị vật", targetMinutes = 240, startedBy = "someone-else", actor = "someone-else" });
        start.StatusCode.Should().Be(HttpStatusCode.Created);
        var started = await start.Content.ReadFromJsonAsync<RecallDrillDto>(Json);
        started!.Status.Should().Be("InProgress");
        started.StartedBy.Should().Be("qa-lead");
        started.StartedAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        started.LotCode.Should().Be(chain.FinishedLotCode);
        started.CustomerOrderCount.Should().Be(1);
        started.ReportSnapshot!.GeneratedBy.Should().Be("qa-lead");
        started.ReportSnapshot.CustomerOrders.Should().ContainSingle(x => x.SalesOrderId == chain.SalesOrderId);

        // Pretend the drill began 5 hours ago, past the 4-hour target.
        await fixture.ExecuteAsync(TenantA, db => db.RecallDrills.Where(x => x.Id == started.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.StartedAt, DateTimeOffset.UtcNow.AddHours(-5))));

        var complete = await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills/{started.Id}/complete", TenantA, "qa-manager", Approve,
            new { notes = "Đã liên hệ đủ khách hàng", completedBy = "someone-else" });
        complete.StatusCode.Should().Be(HttpStatusCode.OK);
        var completed = await complete.Content.ReadFromJsonAsync<RecallDrillDto>(Json);
        completed!.Status.Should().Be("Completed");
        completed.CompletedBy.Should().Be("qa-manager");
        completed.StartedBy.Should().Be("qa-lead");
        completed.CompletionNotes.Should().Be("Đã liên hệ đủ khách hàng");
        completed.ElapsedSeconds.Should().BeInRange(5 * 3600 - 5, 5 * 3600 + 120);
        completed.WithinTarget.Should().BeFalse();

        var again = await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills/{started.Id}/complete", TenantA, "qa-manager", Approve, new { });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var list = await fixture.GetJsonAsync<List<RecallDrillDto>>($"{Base}/recall-drills?lotId={chain.FinishedLotId}", TenantA, "qa-reader", Inspect);
        var listed = list.Should().ContainSingle().Subject;
        listed.Id.Should().Be(started.Id);
        listed.ElapsedSeconds.Should().Be(completed.ElapsedSeconds);
        listed.ReportSnapshot.Should().BeNull("the list leaves the snapshot out");

        var detail = await fixture.GetJsonAsync<RecallDrillDto>($"{Base}/recall-drills/{started.Id}", TenantA, "qa-reader", Inspect);
        detail.ReportSnapshot!.Lot.LotId.Should().Be(chain.FinishedLotId);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_the_report_or_the_drills()
    {
        var chain = await fixture.SeedChainAsync(TenantA);
        var start = await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills", TenantA, "qa-lead", Approve, new { lotId = chain.RawLotId });
        start.StatusCode.Should().Be(HttpStatusCode.Created);
        var drill = await start.Content.ReadFromJsonAsync<RecallDrillDto>(Json);

        (await fixture.SendAsync(HttpMethod.Get, $"{Base}/lots/{chain.RawLotId}/recall-report", TenantB, "other-qa", Inspect))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await fixture.SendAsync(HttpMethod.Get, $"{Base}/lots/{chain.RawLotId}/recall-report.csv", TenantB, "other-qa", Inspect))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills", TenantB, "other-qa", Approve, new { lotId = chain.RawLotId }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills/{drill!.Id}/complete", TenantB, "other-qa", Approve, new { }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await fixture.SendAsync(HttpMethod.Get, $"{Base}/recall-drills/{drill.Id}", TenantB, "other-qa", Inspect))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await fixture.GetJsonAsync<List<RecallDrillDto>>($"{Base}/recall-drills", TenantB, "other-qa", Inspect))
            .Should().NotContain(x => x.Id == drill.Id);

        // Tenant B's own chain does not leak tenant A's orders either.
        var chainB = await fixture.SeedChainAsync(TenantB);
        var reportB = await fixture.GetJsonAsync<RecallReportDto>($"{Base}/lots/{chainB.RawLotId}/recall-report", TenantB, "other-qa", Inspect);
        reportB.CustomerOrders.Should().ContainSingle().Which.SalesOrderId.Should().Be(chainB.SalesOrderId);
        reportB.OneStepBack.SupplierReceipts.Should().ContainSingle().Which.SupplierCode.Should().Be(chainB.SupplierCode);
    }

    [Fact]
    public async Task Without_the_quality_permissions_the_routes_are_forbidden()
    {
        var chain = await fixture.SeedChainAsync(TenantA);
        var production = HisHopePermissions.Manufacturing.ProductionExecute;

        (await fixture.SendAsync(HttpMethod.Get, $"{Base}/lots/{chain.RawLotId}/recall-report", TenantA, "operator", production))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await fixture.SendAsync(HttpMethod.Get, $"{Base}/lots/{chain.RawLotId}/recall-report.csv", TenantA, "operator", "none"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await fixture.SendAsync(HttpMethod.Get, $"{Base}/recall-drills", TenantA, "operator", production))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // Reading is not enough to start a drill.
        (await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills", TenantA, "inspector", Inspect, new { lotId = chain.RawLotId }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var start = await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills", TenantA, "qa-lead", Approve, new { lotId = chain.RawLotId });
        start.StatusCode.Should().Be(HttpStatusCode.Created);
        var drill = await start.Content.ReadFromJsonAsync<RecallDrillDto>(Json);
        (await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills/{drill!.Id}/complete", TenantA, "inspector", Inspect, new { }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Starting_a_drill_for_an_unknown_lot_or_with_an_invalid_target_is_rejected()
    {
        (await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills", TenantA, "qa-lead", Approve, new { lotId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var chain = await fixture.SeedChainAsync(TenantA);
        (await fixture.SendAsync(HttpMethod.Post, $"{Base}/recall-drills", TenantA, "qa-lead", Approve, new { lotId = chain.RawLotId, targetMinutes = 0 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public sealed record RecallTestChain(
    Guid RawLotId, string RawLotCode, string RawSku, Guid FinishedLotId, string FinishedLotCode,
    string SupplierCode, string PurchaseOrderNumber, string ReceiptNumber, string SupplierLotCode,
    string ProductionOrderNumber, string BatchNumber, Guid SalesOrderId, string BuyerUserId);

public sealed class RecallReportHttpFixture : IAsyncLifetime
{
    private PostgreSqlContainer? container;
    private WebApplicationFactory<Program> factory = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        var connection = Environment.GetEnvironmentVariable("MANUFACTURING_TEST_POSTGRES_CONNECTION") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(connection))
        {
            container = new PostgreSqlBuilder()
                .WithImage("postgres:16-alpine")
                .WithDatabase("manufacturingrecall")
                .WithUsername("testuser")
                .WithPassword("testpass123!")
                .WithCleanUp(true)
                .Build();
            await container.StartAsync();
            connection = container.GetConnectionString();
        }

        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:ManufacturingDb", connection);
            builder.UseSetting("ConnectionStrings:ManufacturingDb_customer_acme", connection);
            builder.UseSetting("Persistence:RunMigrationsOnStartup", "true");
            builder.UseSetting("Manufacturing:SeedDemoData", "false");
            builder.UseSetting("TenantRls:Enabled", "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddAuthentication(RecallTestAuthHandler.TestScheme)
                    .AddScheme<AuthenticationSchemeOptions, RecallTestAuthHandler>(RecallTestAuthHandler.TestScheme, _ => { });
                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = RecallTestAuthHandler.TestScheme;
                    options.DefaultChallengeScheme = RecallTestAuthHandler.TestScheme;
                });
            });
        });
        client = factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await factory.DisposeAsync();
        if (container is not null) await container.DisposeAsync();
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string tenant, string user, string permissions, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add(RecallTestAuthHandler.UserHeader, user);
        request.Headers.Add(RecallTestAuthHandler.PermissionsHeader, permissions);
        request.Headers.Add(RecallTestAuthHandler.TenantHeader, tenant);
        request.Headers.Add("X-Signature-Reason", "Recall drill test");
        return client.SendAsync(request);
    }

    public async Task<T> GetJsonAsync<T>(string url, string tenant, string user, string permissions)
    {
        var response = await SendAsync(HttpMethod.Get, url, tenant, user, permissions);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(RecallReportHttpTests.Json))!;
    }

    /// <summary>What CommerceOrderConsumer does with a Commerce.OrderShipped.v1 delivery.</summary>
    public async Task<int> RecordShipmentAsync(CommerceOrderShippedV1 shipped)
    {
        using var tenantScope = HisHopeTenantScope.Begin(shipped.TenantKey);
        return await factory.Services.GetRequiredService<ManufacturingLotShipmentStore>().RecordCommerceShipmentAsync(shipped);
    }

    public async Task ExecuteAsync(string tenant, Func<ManufacturingDbContext, Task> action)
    {
        using var tenantScope = HisHopeTenantScope.Begin(tenant);
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<ManufacturingDbContext>>().CreateDbContextAsync();
        await action(db);
    }

    /// <summary>
    /// Supplier, purchase order and receipt of a raw lot; a production batch that consumed 40 kg of it
    /// into a finished lot; and a commerce order allocated 12 kg of the finished lot.
    /// </summary>
    public async Task<RecallTestChain> SeedChainAsync(string tenant)
    {
        var s = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var now = DateTimeOffset.UtcNow;
        var chain = new RecallTestChain(
            Guid.NewGuid(), $"LOT-RM-{s}", $"RM-MANGO-{s}", Guid.NewGuid(), $"LOT-FG-{s}",
            $"SUP-{s}", $"PO-{s}", $"GRN-{s}", $"SUPLOT-{s}", $"MO-{s}", $"BATCH-{s}", Guid.NewGuid(), $"buyer-{s}");
        var finishedSku = $"FG-MANGO-{s}";
        var supplierId = Guid.NewGuid();
        var purchaseOrderId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var batchReservationId = Guid.NewGuid();
        var transformationId = Guid.NewGuid();

        await ExecuteAsync(tenant, async db =>
        {
            db.Suppliers.Add(new ManufacturingSupplierEntity
            {
                Id = supplierId, TenantKey = tenant, Code = chain.SupplierCode, Name = "Hợp tác xã Xoài Đồng Tháp", LegalName = "HTX Xoài Đồng Tháp",
                ContactPhone = "+84 277 000 000", Active = true, ApprovalStatus = "Approved", CreatedAt = now,
            });
            db.PurchaseOrders.Add(new ManufacturingPurchaseOrderEntity
            {
                Id = purchaseOrderId, TenantKey = tenant, SupplierId = supplierId, OrderNumber = chain.PurchaseOrderNumber, Status = "Received",
                OrderedAt = now.AddDays(-10),
                Lines = [new ManufacturingPurchaseOrderLineEntity { Id = lineId, TenantKey = tenant, MaterialSku = chain.RawSku, OrderedQuantity = 100, ReceivedQuantity = 100, Uom = "kg", UnitPrice = 20000 }],
            });
            db.Lots.AddRange(
                new ManufacturingLotEntity
                {
                    Id = chain.RawLotId, TenantKey = tenant, Sku = chain.RawSku, Quantity = 60, Uom = "kg", Disposition = "Released", LotCode = chain.RawLotCode,
                    LotType = "RawMaterial", QualityStatus = "Passed", ReceivedAt = now.AddDays(-9), CreatedAt = now.AddDays(-9),
                },
                new ManufacturingLotEntity
                {
                    Id = chain.FinishedLotId, TenantKey = tenant, Sku = finishedSku, Quantity = 30, Uom = "kg", Disposition = "Released", LotCode = chain.FinishedLotCode,
                    LotType = "FinishedGood", QualityStatus = "Passed", ManufacturedOn = DateOnly.FromDateTime(now.UtcDateTime.AddDays(-5)), CreatedAt = now.AddDays(-5),
                });
            await db.SaveChangesAsync();

            db.InboundReceipts.Add(new ManufacturingInboundReceiptEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, ReceiptNumber = chain.ReceiptNumber, PurchaseOrderId = purchaseOrderId, PurchaseOrderLineId = lineId,
                LotId = chain.RawLotId, SupplierId = supplierId, SupplierLotCode = chain.SupplierLotCode, FacilityId = "FAC-DT", Quantity = 100,
                AcceptedQuantity = 100, RejectedQuantity = 0, Uom = "kg", ReceivedAt = now.AddDays(-9), DeliveryNoteNumber = $"DN-{s}",
            });
            db.InventoryTransactions.AddRange(
                new ManufacturingInventoryTransactionEntity { Id = Guid.NewGuid(), TenantKey = tenant, LotId = chain.RawLotId, TransactionType = "Receipt", Quantity = 100, Uom = "kg", StockStatus = "Released", CorrelationId = chain.RawLotId, OccurredAt = now.AddDays(-9) },
                new ManufacturingInventoryTransactionEntity { Id = Guid.NewGuid(), TenantKey = tenant, LotId = chain.RawLotId, TransactionType = "Issue", Quantity = 40, Uom = "kg", StockStatus = "Released", CorrelationId = transformationId, OccurredAt = now.AddDays(-5) },
                new ManufacturingInventoryTransactionEntity { Id = Guid.NewGuid(), TenantKey = tenant, LotId = chain.FinishedLotId, TransactionType = "Produce", Quantity = 30, Uom = "kg", StockStatus = "Released", CorrelationId = transformationId, OccurredAt = now.AddDays(-5) });
            db.Recipes.Add(new ManufacturingRecipeEntity
            {
                Id = recipeId, TenantKey = tenant, ProductSku = finishedSku, Version = 1, ProcessStep = "drying", OutputUom = "kg", TargetYieldPercent = 75,
                Active = true, Status = "Approved", CreatedAt = now.AddDays(-30),
            });
            db.ProductionOrders.Add(new ManufacturingProductionOrderEntity
            {
                Id = orderId, TenantKey = tenant, OrderNumber = chain.ProductionOrderNumber, ProductSku = finishedSku, RecipeId = recipeId, RecipeVersion = 1,
                TargetQuantity = 30, OutputUom = "kg", Status = "Completed", CreatedAt = now.AddDays(-6),
            });
            db.ProductionBatches.Add(new ManufacturingProductionBatchEntity
            {
                Id = batchId, TenantKey = tenant, ProductionOrderId = orderId, BatchNumber = chain.BatchNumber, Status = "Completed", PlannedQuantity = 30,
                ActualOutputQuantity = 30, CreatedAt = now.AddDays(-6), StartedAt = now.AddDays(-6), CompletedAt = now.AddDays(-5), OutputLotId = chain.FinishedLotId,
            });
            db.LotReservations.AddRange(
                new ManufacturingLotReservationEntity { Id = batchReservationId, TenantKey = tenant, LotId = chain.RawLotId, ReferenceType = "ProductionBatch", ReferenceId = batchId, Quantity = 40, Uom = "kg", Status = "Consumed", CreatedAt = now.AddDays(-6) },
                new ManufacturingLotReservationEntity { Id = Guid.NewGuid(), TenantKey = tenant, LotId = chain.FinishedLotId, ReferenceType = "SalesOrder", ReferenceId = chain.SalesOrderId, Quantity = 12, Uom = "kg", Status = "Reserved", CreatedAt = now.AddDays(-1) });
            await db.SaveChangesAsync();

            db.ProductionBatchInputs.Add(new ManufacturingProductionBatchInputEntity { Id = Guid.NewGuid(), TenantKey = tenant, ProductionBatchId = batchId, LotId = chain.RawLotId, ReservationId = batchReservationId, Quantity = 40 });
            db.Transformations.Add(new ManufacturingTransformationEntity
            {
                Id = transformationId, TenantKey = tenant, ProcessStep = $"production-batch:{chain.BatchNumber}", OutputLotId = chain.FinishedLotId, RecipeId = recipeId,
                InputQuantity = 40, OutputQuantity = 30, YieldPercent = 75, LossQuantity = 10, CreatedAt = now.AddDays(-5),
                Inputs = [new ManufacturingTransformationInputEntity { TenantKey = tenant, LotId = chain.RawLotId, Quantity = 40 }],
            });
            // What CommerceOrderConsumer stores when it allocates the order.
            var placed = new CommerceOrderPlacedV1(Guid.NewGuid(), 1, now.AddDays(-1), chain.SalesOrderId, tenant, chain.BuyerUserId, 480000,
                [new CommerceOrderLineV1("product-1", finishedSku, 12, 40000, "kg")]);
            db.EventReceipts.Add(new ManufacturingEventReceiptEntity
            {
                Id = placed.EventId, TenantKey = tenant, EventType = CommerceMessagingContract.OrderPlacedRoutingKey,
                AggregateId = chain.SalesOrderId.ToString(), Content = JsonSerializer.Serialize(placed), ReceivedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();

            // Outside a request the lifecycle interceptor stamps created_by with no user; the HTTP
            // writes these rows normally come from always carry one.
            await db.Lots.Where(x => x.Id == chain.RawLotId || x.Id == chain.FinishedLotId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedBy, "recall-seed"));
            await db.Suppliers.Where(x => x.Id == supplierId).ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedBy, "recall-seed"));
        });
        return chain;
    }
}

internal sealed class RecallTestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string TestScheme = "ManufacturingRecallIntegration";
    public const string UserHeader = "X-Test-User";
    /// <summary>Comma-separated permission codes, or "none".</summary>
    public const string PermissionsHeader = "X-Test-Permissions";
    public const string TenantHeader = "X-Test-Tenant";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers[UserHeader].FirstOrDefault() is { Length: > 0 } named ? named : "recall-test";
        var tenant = Request.Headers[TenantHeader].FirstOrDefault() is { Length: > 0 } t ? t : "recall-tenant-a";
        var header = Request.Headers[PermissionsHeader].FirstOrDefault() ?? "none";
        var permissions = header == "none" ? [] : header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var claims = new List<Claim>
        {
            new("sub", user),
            new("preferred_username", user),
            new("tenant_id", tenant),
            new("tenant_membership", tenant),
            new("portal_class", "operator"),
            // Plan 2.1: completing a recall drill is an electronic signature; the user signed in just now.
            new("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("amr", "pwd"),
        };
        claims.AddRange(permissions.Select(code => new Claim("permissions", code)));
        var identity = new ClaimsIdentity(claims, TestScheme);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), TestScheme)));
    }
}
