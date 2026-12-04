using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using His.Hope.AspNetCore.Tenancy;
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
/// Plan 2.5 (server-side paging and search) and 2.4 (CSV export) over HTTP against a migrated
/// PostgreSQL database: the paged envelope, <c>q</c>, the unchanged legacy array, the CSV format,
/// export permissions and the export audit row.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class ManufacturingListExportHttpTests(ManufacturingListExportFixture fixture) : IClassFixture<ManufacturingListExportFixture>
{
    private const string Tenant = "list-export-tenant";
    private const string Base = "/api/v1/manufacturing";
    private static readonly string Inspect = HisHopePermissions.Manufacturing.QualityInspect;
    private static readonly string Inventory = HisHopePermissions.Manufacturing.InventoryManage;
    private static readonly string Procurement = HisHopePermissions.Manufacturing.ProcurementManage;
    private static readonly string Production = HisHopePermissions.Manufacturing.ProductionExecute;

    [Fact]
    public async Task Paging_returns_the_total_and_stable_non_overlapping_pages()
    {
        var sku = await fixture.SeedLotsAsync(Tenant, 7);

        var first = await fixture.GetJsonAsync($"{Base}/lots?sku={sku}&page=1&pageSize=3", Tenant);
        var second = await fixture.GetJsonAsync($"{Base}/lots?sku={sku}&page=2&pageSize=3", Tenant);
        var last = await fixture.GetJsonAsync($"{Base}/lots?sku={sku}&page=3&pageSize=3", Tenant);

        first.GetProperty("totalCount").GetInt32().Should().Be(7);
        first.GetProperty("page").GetInt32().Should().Be(1);
        first.GetProperty("pageSize").GetInt32().Should().Be(3);
        first.GetProperty("totalPages").GetInt32().Should().Be(3);
        first.GetProperty("hasNextPage").GetBoolean().Should().BeTrue();
        first.GetProperty("hasPreviousPage").GetBoolean().Should().BeFalse();
        second.GetProperty("hasPreviousPage").GetBoolean().Should().BeTrue();
        last.GetProperty("hasNextPage").GetBoolean().Should().BeFalse();
        last.GetProperty("items").GetArrayLength().Should().Be(1);

        var codes = new[] { first, second, last }.SelectMany(LotCodes).ToList();
        codes.Should().OnlyHaveUniqueItems().And.HaveCount(7);
        // Newest first: the seeder numbers lots oldest (01) to newest (07).
        codes.Should().Equal(Enumerable.Range(1, 7).Reverse().Select(i => $"{sku}-L{i:00}"));
    }

    [Fact]
    public async Task Page_size_is_capped_at_200_and_filters_still_apply()
    {
        var sku = await fixture.SeedLotsAsync(Tenant, 3, disposition: "Quarantined");

        var page = await fixture.GetJsonAsync($"{Base}/lots?sku={sku}&disposition=Released&page=1&pageSize=5000", Tenant);
        page.GetProperty("pageSize").GetInt32().Should().Be(200);
        page.GetProperty("totalCount").GetInt32().Should().Be(0);

        var quarantined = await fixture.GetJsonAsync($"{Base}/lots?sku={sku}&disposition=Quarantined&page=1", Tenant);
        quarantined.GetProperty("totalCount").GetInt32().Should().Be(3);
        quarantined.GetProperty("pageSize").GetInt32().Should().Be(50);
    }

    [Fact]
    public async Task Q_searches_codes_case_insensitively_and_matches_wildcards_literally()
    {
        var sku = await fixture.SeedLotsAsync(Tenant, 4);

        var one = await fixture.GetJsonAsync($"{Base}/lots?page=1&q={Uri.EscapeDataString(sku.ToLowerInvariant() + "-l03")}", Tenant);
        LotCodes(one).Should().Equal($"{sku}-L03");
        one.GetProperty("totalCount").GetInt32().Should().Be(1);

        var all = await fixture.GetJsonAsync($"{Base}/lots?page=1&q={sku}", Tenant);
        all.GetProperty("totalCount").GetInt32().Should().Be(4);

        (await fixture.GetJsonAsync($"{Base}/lots?page=1&q={Uri.EscapeDataString(sku + "%")}", Tenant))
            .GetProperty("totalCount").GetInt32().Should().Be(0, "% is matched literally, not as a wildcard");

        // q without page keeps the legacy array shape.
        var legacySearch = await fixture.GetJsonAsync($"{Base}/lots?q={sku}-L0&limit=2", Tenant);
        legacySearch.ValueKind.Should().Be(JsonValueKind.Array);
        legacySearch.GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Without_page_the_lists_still_return_the_legacy_array_honouring_limit()
    {
        var sku = await fixture.SeedLotsAsync(Tenant, 5);

        var lots = await fixture.GetJsonAsync($"{Base}/lots?sku={sku}&limit=2", Tenant);
        lots.ValueKind.Should().Be(JsonValueKind.Array);
        lots.GetArrayLength().Should().Be(2);
        lots[0].GetProperty("lotCode").GetString().Should().Be($"{sku}-L05");

        foreach (var list in LegacyLists)
            (await fixture.GetJsonAsync($"{Base}/{list}{(list.Contains('?') ? '&' : '?')}limit=3", Tenant)).ValueKind
                .Should().Be(JsonValueKind.Array, list);
    }

    public static readonly string[] LegacyLists =
    [
        "lots", "production-orders", "production-batches", "deviations", "capas", "purchase-orders", "suppliers",
        "supplier-rfqs", "recipes", "product-specifications", "quality-samples", "maintenance-work-orders",
        "machines", "materials", "products", "quality-inspections", "inventory-transactions",
    ];

    public static TheoryData<string> PagedLists()
    {
        var data = new TheoryData<string>();
        foreach (var list in LegacyLists.Append($"lots/{Guid.Empty}/quality-inspections").Append($"lots/{Guid.Empty}/inventory-transactions"))
            data.Add(list);
        return data;
    }

    [Theory]
    [MemberData(nameof(PagedLists))]
    public async Task Every_list_answers_page_and_q_with_the_paged_envelope(string list)
    {
        var page = await fixture.GetJsonAsync($"{Base}/{list}?page=1&pageSize=5&q=x%25_%5C'z", Tenant);
        page.ValueKind.Should().Be(JsonValueKind.Object);
        page.GetProperty("items").ValueKind.Should().Be(JsonValueKind.Array);
        page.GetProperty("totalCount").GetInt32().Should().Be(0);
        page.GetProperty("pageSize").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task Search_reaches_each_lists_codes_and_numbers()
    {
        var seed = await fixture.SeedDocumentsAsync(Tenant);

        async Task<int> Total(string url) => (await fixture.GetJsonAsync(url, Tenant)).GetProperty("totalCount").GetInt32();
        (await Total($"{Base}/production-orders?page=1&q={seed.OrderNumber}")).Should().Be(1);
        (await Total($"{Base}/production-batches?page=1&q={seed.BatchNumber}")).Should().Be(1);
        (await Total($"{Base}/production-batches?page=1&q={seed.OrderNumber}")).Should().Be(1, "a batch is found by its order number");
        (await Total($"{Base}/purchase-orders?page=1&q={seed.PurchaseOrderNumber}")).Should().Be(1);
        (await Total($"{Base}/purchase-orders?page=1&q={seed.SupplierCode}")).Should().Be(1, "a PO is found by its supplier code");
        (await Total($"{Base}/suppliers?page=1&q={seed.SupplierCode}")).Should().Be(1);
        (await Total($"{Base}/deviations?page=1&q={seed.BatchNumber}")).Should().Be(1);
        (await Total($"{Base}/capas?page=1&q={seed.CapaTitle}")).Should().Be(1);
        (await Total($"{Base}/quality-inspections?page=1&q={seed.LotCode}")).Should().Be(1);
        (await Total($"{Base}/inventory-transactions?page=1&q={seed.LotCode}")).Should().Be(1);
        (await Total($"{Base}/recipes?page=1&q={seed.ProductSku}")).Should().Be(1);
    }

    public static TheoryData<string, string> Exports() => new()
    {
        { "lots", Inventory },
        { "production-orders", Production },
        { "production-batches", Production },
        { "quality-inspections", Inspect },
        { "deviations", Inspect },
        { "capas", Inspect },
        { "purchase-orders", Procurement },
    };

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task Each_csv_has_the_bom_the_header_block_and_rows(string list, string permission)
    {
        await fixture.SeedDocumentsAsync(Tenant);

        var response = await fixture.SendAsync($"{Base}/{list}.csv?status=Open", Tenant, "qa-xuat-file", permission);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        response.Content.Headers.ContentDisposition!.FileName.Should().StartWith(list + "-" + Tenant);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
        var lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n");

        lines.Should().Contain($"Đơn vị (Tenant),{Tenant}");
        lines.Should().Contain("Người xuất (Generated by),qa-xuat-file");
        lines.Should().Contain(l => l.StartsWith("Thời điểm xuất UTC (Generated at)," + DateTime.UtcNow.ToString("yyyy-MM-dd")));
        var rowsLine = lines.Single(l => l.StartsWith("Số dòng (Rows),"));
        var headerEnd = Array.IndexOf(lines, "");
        headerEnd.Should().BeGreaterThan(0);
        var dataRows = lines.Skip(headerEnd + 2).Where(l => l.Length > 0).ToList();
        dataRows.Should().NotBeEmpty();
        rowsLine.Should().Be($"Số dòng (Rows),{dataRows.Count}");
        if (list != "lots")
            lines.Should().Contain("Bộ lọc (Filter) status,Open");
    }

    [Fact]
    public async Task Csv_cells_that_look_like_formulas_are_escaped()
    {
        var sku = await fixture.SeedLotsAsync(Tenant, 1, lotCodePrefix: "=HYPERLINK(\"http://x\",\"y\")");

        var response = await fixture.SendAsync($"{Base}/lots.csv?sku={sku}", Tenant, "qa", Inspect);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync());
        text.Should().Contain("\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")");
        text.Should().NotContain(",=HYPERLINK");
        text.Should().Contain($"Bộ lọc (Filter) sku,{sku}");
    }

    [Theory]
    [MemberData(nameof(Exports))]
    public async Task Export_without_the_permission_is_forbidden(string list, string permission)
    {
        var other = permission == Procurement ? Inspect : Procurement;
        (await fixture.SendAsync($"{Base}/{list}.csv", Tenant, "no-export", "none")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await fixture.SendAsync($"{Base}/{list}.csv", Tenant, "no-export", other)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Lot_export_accepts_inventory_manage_or_quality_inspect()
    {
        (await fixture.SendAsync($"{Base}/lots.csv", Tenant, "kho", Inventory)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await fixture.SendAsync($"{Base}/lots.csv", Tenant, "qc", Inspect)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await fixture.SendAsync($"{Base}/lots.csv", Tenant, "sx", Production)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Each_export_writes_a_chained_export_audit_row()
    {
        var sku = await fixture.SeedLotsAsync(Tenant, 2);
        var user = $"auditor-{Guid.NewGuid():N}"[..20];

        var response = await fixture.SendAsync($"{Base}/lots.csv?sku={sku}&disposition=Released", Tenant, user, Inspect);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        ManufacturingAuditEventEntity? row = null;
        await fixture.ExecuteAsync(Tenant, async db =>
            row = await db.AuditEvents.AsNoTracking().SingleOrDefaultAsync(x => x.Actor == user));
        row.Should().NotBeNull();
        row!.Action.Should().Be("Export");
        row.EntityType.Should().Be("ManufacturingExport");
        row.TenantKey.Should().Be(Tenant);
        row.Hash.Should().NotBeNullOrWhiteSpace("the export row is linked into the tenant's audit chain");
        using var details = JsonDocument.Parse(row.Details);
        details.RootElement.GetProperty("list").GetString().Should().Be("lots");
        details.RootElement.GetProperty("format").GetString().Should().Be("csv");
        details.RootElement.GetProperty("rows").GetInt32().Should().Be(2);
        details.RootElement.GetProperty("truncated").GetBoolean().Should().BeFalse();
        details.RootElement.GetProperty("filters").GetProperty("sku").GetString().Should().Be(sku);
        details.RootElement.GetProperty("filters").GetProperty("disposition").GetString().Should().Be("Released");

        // A refused export leaves no row.
        var refused = $"refused-{Guid.NewGuid():N}"[..20];
        (await fixture.SendAsync($"{Base}/lots.csv", Tenant, refused, "none")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await fixture.ExecuteAsync(Tenant, async db =>
            (await db.AuditEvents.AsNoTracking().AnyAsync(x => x.Actor == refused)).Should().BeFalse());
    }

    private static IEnumerable<string> LotCodes(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("lotCode").GetString()!).ToList();
}

public sealed record ListExportSeed(
    string LotCode, string ProductSku, string OrderNumber, string BatchNumber, string SupplierCode,
    string PurchaseOrderNumber, string CapaTitle);

public sealed class ManufacturingListExportFixture : IAsyncLifetime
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
                .WithDatabase("manufacturinglists")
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
                services.AddAuthentication(ListExportTestAuthHandler.TestScheme)
                    .AddScheme<AuthenticationSchemeOptions, ListExportTestAuthHandler>(ListExportTestAuthHandler.TestScheme, _ => { });
                services.PostConfigure<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = ListExportTestAuthHandler.TestScheme;
                    options.DefaultChallengeScheme = ListExportTestAuthHandler.TestScheme;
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

    public Task<HttpResponseMessage> SendAsync(string url, string tenant, string user, string permissions)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(ListExportTestAuthHandler.UserHeader, user);
        request.Headers.Add(ListExportTestAuthHandler.PermissionsHeader, permissions);
        request.Headers.Add(ListExportTestAuthHandler.TenantHeader, tenant);
        return client.SendAsync(request);
    }

    public Task<HttpResponseMessage> PostJsonAsync(string url, object body, string tenant, string user, string permissions)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add(ListExportTestAuthHandler.UserHeader, user);
        request.Headers.Add(ListExportTestAuthHandler.PermissionsHeader, permissions);
        request.Headers.Add(ListExportTestAuthHandler.TenantHeader, tenant);
        return client.SendAsync(request);
    }

    public async Task<JsonElement> GetJsonAsync(string url, string tenant)
    {
        var response = await SendAsync(url, tenant, "list-reader", "none");
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>())!;
    }

    public async Task ExecuteAsync(string tenant, Func<ManufacturingDbContext, Task> action)
    {
        using var tenantScope = HisHopeTenantScope.Begin(tenant);
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<ManufacturingDbContext>>().CreateDbContextAsync();
        await action(db);
    }

    /// <summary>Lots <c>{sku}-L01</c> (oldest) .. <c>{sku}-Lnn</c> (newest) of a fresh SKU; returns the SKU.</summary>
    public async Task<string> SeedLotsAsync(string tenant, int count, string disposition = "Released", string? lotCodePrefix = null)
    {
        var sku = $"SKU{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        var now = DateTimeOffset.UtcNow;
        await ExecuteAsync(tenant, async db =>
        {
            var ids = new List<Guid>();
            for (var i = 1; i <= count; i++)
            {
                var id = Guid.NewGuid();
                ids.Add(id);
                db.Lots.Add(new ManufacturingLotEntity
                {
                    Id = id, TenantKey = tenant, Sku = sku, Quantity = 10 * i, Uom = "kg", Disposition = disposition,
                    LotCode = $"{lotCodePrefix ?? sku}-L{i:00}", LotType = "RawMaterial", QualityStatus = "Passed",
                });
            }
            await db.SaveChangesAsync();
            // The lifecycle interceptor stamps created_at/created_by on insert (no user outside a request):
            // set them afterwards so the lots have a known order, oldest L01 to newest Lnn.
            for (var i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                var createdAt = now.AddMinutes(-ids.Count + i);
                await db.Lots.Where(x => x.Id == id).ExecuteUpdateAsync(u => u
                    .SetProperty(x => x.CreatedBy, "list-seed")
                    .SetProperty(x => x.CreatedAt, createdAt));
            }
        });
        return sku;
    }

    /// <summary>One of each exported document (status "Open" where the list has one), linked together.</summary>
    public async Task<ListExportSeed> SeedDocumentsAsync(string tenant)
    {
        var s = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var seed = new ListExportSeed($"LOTX-{s}", $"FGX-{s}", $"MOX-{s}", $"BTX-{s}", $"SUPX-{s}", $"POX-{s}", $"CAPAX-{s}");
        var now = DateTimeOffset.UtcNow;
        var lotId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        await ExecuteAsync(tenant, async db =>
        {
            db.Lots.Add(new ManufacturingLotEntity { Id = lotId, TenantKey = tenant, Sku = seed.ProductSku, Quantity = 5, Uom = "kg", Disposition = "Released", LotCode = seed.LotCode, LotType = "FinishedGood", QualityStatus = "Passed", CreatedAt = now });
            db.Suppliers.Add(new ManufacturingSupplierEntity { Id = supplierId, TenantKey = tenant, Code = seed.SupplierCode, Name = $"Nhà cung cấp {s}", LegalName = $"NCC {s}", Active = true, ApprovalStatus = "Approved", CreatedAt = now });
            db.Recipes.Add(new ManufacturingRecipeEntity { Id = recipeId, TenantKey = tenant, ProductSku = seed.ProductSku, Version = 1, ProcessStep = "drying", OutputUom = "kg", TargetYieldPercent = 80, Active = true, Status = "Approved", CreatedAt = now });
            await db.SaveChangesAsync();

            db.PurchaseOrders.Add(new ManufacturingPurchaseOrderEntity
            {
                Id = Guid.NewGuid(), TenantKey = tenant, SupplierId = supplierId, OrderNumber = seed.PurchaseOrderNumber, Status = "Open", OrderedAt = now,
                Lines = [new ManufacturingPurchaseOrderLineEntity { Id = Guid.NewGuid(), TenantKey = tenant, MaterialSku = "RM-1", OrderedQuantity = 10, ReceivedQuantity = 0, Uom = "kg", UnitPrice = 1000 }],
            });
            db.ProductionOrders.Add(new ManufacturingProductionOrderEntity { Id = orderId, TenantKey = tenant, OrderNumber = seed.OrderNumber, ProductSku = seed.ProductSku, RecipeId = recipeId, RecipeVersion = 1, TargetQuantity = 5, OutputUom = "kg", Status = "Open", CreatedAt = now });
            db.ProductionBatches.Add(new ManufacturingProductionBatchEntity { Id = batchId, TenantKey = tenant, ProductionOrderId = orderId, BatchNumber = seed.BatchNumber, Status = "Open", PlannedQuantity = 5, CreatedAt = now });
            db.QualityInspections.Add(new ManufacturingQualityInspectionEntity { Id = Guid.NewGuid(), TenantKey = tenant, LotId = lotId, Status = "Open", MoisturePercent = 12.5m, Inspector = "qc-1", InspectedAt = now });
            db.InventoryTransactions.Add(new ManufacturingInventoryTransactionEntity { Id = Guid.NewGuid(), TenantKey = tenant, LotId = lotId, TransactionType = "Receipt", Quantity = 5, Uom = "kg", StockStatus = "Released", CorrelationId = lotId, OccurredAt = now });
            await db.SaveChangesAsync();

            db.Deviations.Add(new ManufacturingDeviationEntity { Id = Guid.NewGuid(), TenantKey = tenant, ProductionBatchId = batchId, Type = "Process", Description = "-1 kg lệch", Impact = "Low", Status = "Open", RequestedBy = "op-1", CreatedAt = now });
            db.Capas.Add(new ManufacturingCapaEntity { Id = Guid.NewGuid(), TenantKey = tenant, Title = seed.CapaTitle, ProblemDescription = "@SUM(1)", Owner = "qa-1", Status = "Open", CreatedAt = now });
            await db.SaveChangesAsync();
            await db.Lots.Where(x => x.Id == lotId).ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedBy, "list-seed"));
            await db.Suppliers.Where(x => x.Id == supplierId).ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedBy, "list-seed"));
        });
        return seed;
    }
}

internal sealed class ListExportTestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string TestScheme = "ManufacturingListExportIntegration";
    public const string UserHeader = "X-Test-User";
    /// <summary>Comma-separated permission codes, or "none".</summary>
    public const string PermissionsHeader = "X-Test-Permissions";
    public const string TenantHeader = "X-Test-Tenant";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers[UserHeader].FirstOrDefault() is { Length: > 0 } named ? named : "list-test";
        var tenant = Request.Headers[TenantHeader].FirstOrDefault() is { Length: > 0 } t ? t : "list-export-tenant";
        var header = Request.Headers[PermissionsHeader].FirstOrDefault() ?? "none";
        var permissions = header == "none" ? [] : header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var claims = new List<Claim>
        {
            new("sub", user),
            new("preferred_username", user),
            new("tenant_id", tenant),
            new("tenant_membership", tenant),
            new("portal_class", "operator"),
        };
        claims.AddRange(permissions.Select(code => new Claim("permissions", code)));
        var identity = new ClaimsIdentity(claims, TestScheme);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), TestScheme)));
    }
}
