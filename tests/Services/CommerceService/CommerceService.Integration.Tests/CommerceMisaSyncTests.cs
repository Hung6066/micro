using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using His.Hope.CommerceService.Application.Accounting;
using His.Hope.CommerceService.Infrastructure.Accounting;
using His.Hope.CommerceService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class MisaDocumentsTests
{
    private static MisaSoldLine Line(decimal qty, decimal gross) => new("XOAI300", "Xoài sấy dẻo 300", "hũ", "TP", 1, "5112", qty, gross);

    [Fact]
    public void Lines_keep_what_the_buyer_paid_and_split_vat_per_line()
    {
        var lines = MisaDocuments.Split([Line(3, 3 * 89_000m), Line(7, 7 * 98_000m)], 8m);

        lines.Sum(x => x.Amount + x.VatAmount).Should().Be(3 * 89_000m + 7 * 98_000m);
        lines[0].Amount.Should().Be(247_222m); // 267 000 / 1.08 = 247 222.2
        lines[0].VatAmount.Should().Be(19_778m);
        lines[0].UnitPrice.Should().Be(82_407.3333m);
    }

    [Theory]
    [InlineData(8, 8, "8%")]
    [InlineData(10, 10, "10%")]
    [InlineData(0, 0, "0%")]
    [InlineData(3.5, -3, "KHAC:3.5%")]
    public void Vat_rates_use_each_products_encoding(double percent, int amis, string meInvoice)
    {
        MisaDocuments.AmisVatRate((decimal)percent).Should().Be(amis);
        MisaDocuments.MeInvoiceVatRateName((decimal)percent).Should().Be(meInvoice);
    }

    [Fact]
    public void Callback_signature_is_hmac_sha256_of_data_keyed_with_the_client_id()
    {
        const string data = "[{\"org_refid\":\"x\",\"success\":true}]";
        using var hmac = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes("client-1"));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(data))).ToLowerInvariant();

        MisaDocuments.AmisSignatureValid(data, signature, "client-1").Should().BeTrue();
        MisaDocuments.AmisSignatureValid(data, signature.ToUpperInvariant(), "client-1").Should().BeTrue();
        MisaDocuments.AmisSignatureValid(data + " ", signature, "client-1").Should().BeFalse();
        MisaDocuments.AmisSignatureValid(data, signature, "client-2").Should().BeFalse();
    }

    [Fact]
    public void Sales_voucher_books_credit_sale_to_receivable_and_the_items_revenue_account()
    {
        var sale = new MisaSale(Guid.NewGuid(), "BH-1", new DateOnly(2026, 12, 5), new MisaBuyer("0312345678", "Cty A", "0312345678", "HCM", "", ""),
            "Bán hàng", 30, 8m, MisaDocuments.Split([Line(2, 216_000m)], 8m));
        var json = JsonSerializer.Serialize(MisaDocuments.AmisSalesVoucher(sale, Guid.NewGuid(), new MisaAccounts(), withOutward: false));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetProperty("voucher_type").GetInt32().Should().Be(13);
        root.GetProperty("reftype").GetInt32().Should().Be(3530);
        root.GetProperty("total_amount").GetDecimal().Should().Be(200_000m);
        root.GetProperty("total_vat_amount").GetDecimal().Should().Be(16_000m);
        var line = root.GetProperty("detail")[0];
        line.GetProperty("debit_account").GetString().Should().Be("131");
        line.GetProperty("credit_account").GetString().Should().Be("5112");
        line.GetProperty("vat_account").GetString().Should().Be("33311");
        line.GetProperty("vat_rate").GetInt32().Should().Be(8);
        root.TryGetProperty("in_outward", out _).Should().BeFalse();
    }

    [Fact]
    public void Receipts_debit_bank_or_cash_against_receivable()
    {
        var buyer = new MisaBuyer("0312345678", "Cty A", "0312345678", "HCM", "", "");
        using var bank = JsonDocument.Parse(JsonSerializer.Serialize(MisaDocuments.AmisReceipt(
            new MisaReceipt(Guid.NewGuid(), "PT-1", new DateOnly(2026, 12, 5), buyer, 500_000m, Cash: false, "Thu"), Guid.NewGuid(), new MisaAccounts(), "123")));
        bank.RootElement.GetProperty("voucher_type").GetInt32().Should().Be(1);
        bank.RootElement.GetProperty("reftype").GetInt32().Should().Be(1500);
        bank.RootElement.GetProperty("detail")[0].GetProperty("debit_account").GetString().Should().Be("11211");
        bank.RootElement.GetProperty("bank_account_number").GetString().Should().Be("123");

        using var cash = JsonDocument.Parse(JsonSerializer.Serialize(MisaDocuments.AmisReceipt(
            new MisaReceipt(Guid.NewGuid(), "PT-2", new DateOnly(2026, 12, 5), buyer, 500_000m, Cash: true, "Thu"), Guid.NewGuid(), new MisaAccounts(), "123")));
        cash.RootElement.GetProperty("voucher_type").GetInt32().Should().Be(5);
        cash.RootElement.GetProperty("detail")[0].GetProperty("debit_account").GetString().Should().Be("1111");
        cash.RootElement.GetProperty("detail")[0].GetProperty("credit_account").GetString().Should().Be("131");
    }

    [Fact]
    public void Callback_data_is_read_from_a_json_string_or_an_array()
    {
        var id = Guid.NewGuid();
        var array = $"[{{\"org_refid\":\"{id}\",\"success\":false,\"error_code\":\"InvalidParam\",\"error_message\":\"x\"}}]";
        using var asString = JsonDocument.Parse(JsonSerializer.Serialize(array));
        using var asArray = JsonDocument.Parse(array);
        foreach (var data in new[] { asString.RootElement, asArray.RootElement })
            CommerceMisaSync.ParseCallbackData(data).Should().ContainSingle().Which.Should().Be(new MisaCallbackResult(id, false, "InvalidParam", "x"));
    }
}

public sealed class CommerceMisaSyncTests : IAsyncLifetime
{
    private const string Tenant = "tenant-misa";
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commercemisa").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();

    private Factory factory = null!;
    private FakeMisa misa = null!;
    private CommerceMisaOptions settings = null!;
    private CommerceMisaSync sync = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new Factory(container.GetConnectionString());
        await using (var db = factory.CreateDbContext()) await db.Database.MigrateAsync();
        misa = new FakeMisa();
        settings = new CommerceMisaOptions
        {
            Enabled = true,
            TenantKey = Tenant,
            SyncFrom = DateTimeOffset.UtcNow.AddDays(-1),
            Amis = new CommerceMisaAmisOptions
            {
                Enabled = true, BaseUrl = "https://amis.test/apis", ClientId = "client-1", AccessCode = "code", OrgCompanyCode = "nacoms",
                BranchId = Guid.NewGuid(), BankAccountNumber = "120", ShippingItemCode = "VC",
            },
            MeInvoice = new CommerceMisaMeInvoiceOptions
            {
                Enabled = true, BaseUrl = "https://meinvoice.test/apis/itg/meinvoice", ClientId = "mi", ClientSecret = "secret",
                Username = "u", Password = "p", InvSeries = "1C26TNC",
            },
        };
        var monitor = new Monitor(settings);
        var http = new Clients(misa);
        sync = new CommerceMisaSync(factory, monitor, new MisaAmisClient(http, monitor, TimeProvider.System),
            new MeInvoiceClient(http, monitor, TimeProvider.System), TimeProvider.System, NullLogger<CommerceMisaSync>.Instance);
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    private async Task<(Guid OrganizationId, Guid OrderId)> ShippedCompanyOrderAsync(string taxCode, string sku, decimal shippingFee = 0)
    {
        await using var db = factory.CreateDbContext();
        var organization = new CommerceBuyerOrganizationEntity
        {
            Id = Guid.NewGuid(), TenantKey = Tenant, Code = "KH-" + Guid.NewGuid().ToString("N")[..6], LegalName = "Công ty A", TaxCode = taxCode,
            Status = "active", PaymentTerms = "net30", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
        };
        db.BuyerOrganizations.Add(organization);
        if (!await db.Products.AnyAsync(x => x.TenantKey == Tenant && x.Sku == sku))
            db.Products.Add(new CommerceProductEntity { Id = Guid.NewGuid(), TenantKey = Tenant, Sku = sku, Name = "Xoài sấy dẻo", UnitPrice = 108_000m, WholesaleUnitPrice = 100_000m, MinOrderQty = 1 });
        var orderId = Guid.NewGuid();
        db.Orders.Add(new CommerceOrderEntity
        {
            Id = orderId, TenantKey = Tenant, BuyerUserId = "buyer-1", Status = "shipped", TotalAmount = 216_000m + shippingFee, Currency = "VND",
            VatRate = 0.08m, VatAmount = 16_000m, OrganizationId = organization.Id, ShippingFee = shippingFee, PaymentMethod = "bank_transfer",
            CreatedAt = DateTimeOffset.UtcNow,
            Lines = [new CommerceOrderLineEntity { Id = Guid.NewGuid(), TenantKey = Tenant, OrderId = orderId, ProductId = Guid.NewGuid(), Sku = sku, Name = "Xoài sấy dẻo", Quantity = 2, UnitPrice = 108_000m, Uom = "PACK" }],
        });
        db.ReceivableEntries.Add(new CommerceReceivableEntryEntity
        {
            Id = Guid.NewGuid(), TenantKey = Tenant, OrganizationId = organization.Id, Kind = CommerceReceivableKinds.Invoice, OrderId = orderId,
            Reference = $"order:{orderId:D}", Amount = 216_000m + shippingFee, OccurredAt = DateTimeOffset.UtcNow, Source = "system",
        });
        await db.SaveChangesAsync();
        return (organization.Id, orderId);
    }

    private async Task<CommerceMisaSyncView> ItemAsync(string target, string kind, string source) =>
        (await sync.ListAsync(Tenant, target, null, 0, 200, default)).Single(x => x.Kind == kind && x.SourceKey == source);

    [Fact]
    public async Task A_shipped_company_order_becomes_an_amis_sale_and_a_meinvoice_invoice()
    {
        misa.AmisCustomers.Add("0312345678");
        var (_, orderId) = await ShippedCompanyOrderAsync("0312345678", "XOAI-300");
        await sync.SaveMappingAsync(Tenant, "XOAI-300", new CommerceMisaMappingInput("XOAI300", "Xoài sấy dẻo 300", "hũ", "TP", 1, "5112"), "op", default);

        await sync.RunAsync(default);

        var sale = await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"));
        sale.Status.Should().Be(MisaSyncStatuses.Sent);
        var pushed = misa.AmisVouchers.Should().ContainSingle().Subject;
        pushed.GetProperty("org_refid").GetGuid().Should().Be(sale.Id);
        pushed.GetProperty("account_object_code").GetString().Should().Be("0312345678");
        pushed.GetProperty("detail")[0].GetProperty("inventory_item_code").GetString().Should().Be("XOAI300");

        var invoice = await ItemAsync(MisaTargets.MeInvoice, MisaSyncKinds.Invoice, orderId.ToString("D"));
        invoice.Status.Should().Be(MisaSyncStatuses.Done, invoice.LastError);
        invoice.ExternalRef.Should().Contain("00000001").And.Contain("TX-1");
        misa.Invoices.Should().ContainSingle().Which.GetProperty("TotalAmount").GetDecimal().Should().Be(216_000m);

        (await sync.ApplyCallbackAsync([new MisaCallbackResult(sale.Id, true, "", "")], default)).Should().Be(1);
        (await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"))).Status.Should().Be(MisaSyncStatuses.Done);

        // A second pass sends nothing again.
        await sync.RunAsync(default);
        misa.AmisVouchers.Should().HaveCount(1);
        misa.Invoices.Should().HaveCount(1);
    }

    [Fact]
    public async Task An_unknown_customer_is_created_in_amis_before_its_sale()
    {
        var (organizationId, orderId) = await ShippedCompanyOrderAsync("0399999999", "XOAI-500");
        await sync.SaveMappingAsync(Tenant, "XOAI-500", new CommerceMisaMappingInput("XOAI500", "", "hũ", "TP", 1, "5112"), "op", default);

        await sync.RunAsync(default);

        var customer = await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Customer, organizationId.ToString("D"));
        (await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"))).Status.Should().Be(MisaSyncStatuses.Pending);
        misa.AmisVouchers.Should().BeEmpty();

        // Next pass pushes the customer; once AMIS confirms it, the sale goes.
        await sync.RunAsync(default);
        misa.AmisCustomerPushes.Should().ContainSingle().Which.GetProperty("account_object_code").GetString().Should().Be("0399999999");
        await sync.ApplyCallbackAsync([new MisaCallbackResult(customer.Id, true, "", "")], default);
        await using (var db = factory.CreateDbContext())
            await db.MisaSyncItems.Where(x => x.Kind == MisaSyncKinds.Sale).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        await sync.RunAsync(default);
        (await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"))).Status.Should().Be(MisaSyncStatuses.Sent);
    }

    [Fact]
    public async Task An_unmapped_sku_stops_the_sale_until_it_is_mapped()
    {
        misa.AmisCustomers.Add("0311111111");
        var (_, orderId) = await ShippedCompanyOrderAsync("0311111111", "THOM-500", shippingFee: 30_000m);

        await sync.RunAsync(default);

        var sale = await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"));
        sale.Status.Should().Be(MisaSyncStatuses.Failed);
        sale.LastError.Should().StartWith("ItemNotMapped").And.Contain("THOM-500");

        await sync.SaveMappingAsync(Tenant, "THOM-500", new CommerceMisaMappingInput("thom500", "", "hũ", "TP", 1, "5112"), "op", default);
        (await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"))).Status.Should().Be(MisaSyncStatuses.Pending);
        await sync.RunAsync(default);

        var voucher = misa.AmisVouchers.Should().ContainSingle().Subject;
        voucher.GetProperty("detail").GetArrayLength().Should().Be(2);
        voucher.GetProperty("detail")[1].GetProperty("inventory_item_code").GetString().Should().Be("VC");
        (voucher.GetProperty("total_amount").GetDecimal() + voucher.GetProperty("total_vat_amount").GetDecimal()).Should().Be(246_000m);
    }

    [Fact]
    public async Task A_failed_callback_marks_the_document_failed_and_retry_resends_it()
    {
        misa.AmisCustomers.Add("0322222222");
        var (_, orderId) = await ShippedCompanyOrderAsync("0322222222", "CHANH-200");
        await sync.SaveMappingAsync(Tenant, "CHANH-200", new CommerceMisaMappingInput("CHANH200", "", "Túi", "TP", 1, "5112"), "op", default);
        await sync.RunAsync(default);
        var sale = await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"));

        await sync.ApplyCallbackAsync([new MisaCallbackResult(sale.Id, false, "InvalidParam", "stock_code không tồn tại")], default);
        var failed = await ItemAsync(MisaTargets.Amis, MisaSyncKinds.Sale, orderId.ToString("D"));
        failed.Status.Should().Be(MisaSyncStatuses.Failed);
        failed.LastError.Should().Contain("stock_code");

        (await sync.RetryAsync(Tenant, sale.Id, default)).Should().BeTrue();
        await sync.RunAsync(default);
        misa.AmisVouchers.Should().HaveCount(2);
        misa.AmisVouchers.Select(v => v.GetProperty("org_refid").GetGuid()).Distinct().Should().ContainSingle().Which.Should().Be(sale.Id);
    }

    [Fact]
    public async Task Nothing_is_sent_before_sync_from_or_when_off()
    {
        settings.SyncFrom = DateTimeOffset.UtcNow.AddDays(1);
        await ShippedCompanyOrderAsync("0333333333", "XOAI-150");
        await sync.RunAsync(default);
        (await sync.ListAsync(Tenant, null, null, 0, 50, default)).Should().BeEmpty();

        settings.SyncFrom = DateTimeOffset.UtcNow.AddDays(-1);
        settings.Enabled = false;
        await sync.RunAsync(default);
        (await sync.ListAsync(Tenant, null, null, 0, 50, default)).Should().BeEmpty();
    }

    private sealed class FakeMisa : HttpMessageHandler
    {
        public List<string> AmisCustomers { get; } = [];
        public List<JsonElement> AmisVouchers { get; } = [];
        public List<JsonElement> AmisCustomerPushes { get; } = [];
        public List<JsonElement> Invoices { get; } = [];
        private int invoiceNo;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            using var doc = body.Length > 0 ? JsonDocument.Parse(body) : null;
            object response = path switch
            {
                _ when path.EndsWith("/amiskt/v1/token") => new { Success = true, Data = new { access_token = "amis-token", expired_time = DateTime.Now.AddHours(12).ToString("s") } },
                _ when path.EndsWith("/amiskt/v1/get_dictionary") => new
                {
                    Success = true,
                    Data = doc!.RootElement.GetProperty("data_type").GetInt32() == 1
                        ? AmisCustomers.Select(code => (object)new { account_object_code = code }).ToArray()
                        : [],
                },
                _ when path.EndsWith("/amiskt/v1/save") => Record(AmisVouchers, doc!.RootElement.GetProperty("voucher")),
                _ when path.EndsWith("/amiskt/v1/save_dictionary") => Record(AmisCustomerPushes, doc!.RootElement.GetProperty("dictionary")),
                _ when path.EndsWith("/amiskt/v1/get_call_back_detail_error") => new { Success = true, Data = Array.Empty<object>() },
                _ when path.EndsWith("/invoice/token") => new { Success = true, Data = "mi-token" },
                _ when path.EndsWith("/invoice/publishing") => Publish(doc!.RootElement.GetProperty("InvoiceData")[0]),
                _ => new { Success = false, ErrorCode = "NotFound" },
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json") };
        }

        private static object Record(List<JsonElement> sink, JsonElement items)
        {
            foreach (var item in items.EnumerateArray()) sink.Add(item.Clone());
            return new { Success = true, Data = "queued" };
        }

        private object Publish(JsonElement invoice)
        {
            Invoices.Add(invoice.Clone());
            var number = (++invoiceNo).ToString("00000000");
            var result = JsonSerializer.Serialize(new[] { new { RefID = invoice.GetProperty("RefID").GetString(), TransactionID = $"TX-{invoiceNo}", InvSeries = "C26TNC", InvNo = number, InvDate = "2026-12-05", ErrorCode = (string?)null } });
            return new { success = true, errorCode = (string?)null, publishInvoiceResult = result };
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Monitor(CommerceMisaOptions value) : IOptionsMonitor<CommerceMisaOptions>
    {
        public CommerceMisaOptions CurrentValue => value;
        public CommerceMisaOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<CommerceMisaOptions, string?> listener) => null;
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);

        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
