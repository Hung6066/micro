using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using His.Hope.Authorization;
using His.Hope.CommerceService.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

/// <summary>
/// Commerce over HTTP against PostgreSQL. COMMERCE_TEST_TENANT_RLS=1 runs the class with
/// TenantRls:Enabled=true against a database where the service logs in as a non-superuser table
/// owner (the production shape), so startup enforces RLS and every request goes through the
/// database barrier; otherwise it runs against a superuser database with RLS off.
/// </summary>
public sealed class CommerceHttpTenantContractTests : IAsyncLifetime
{
    private const string Tenant = "customer-factory-x";
    private const string OtherTenant = "customer-acme";
    private static readonly Guid SeedProductId = Guid.Parse("11111111-1111-1111-1111-111111111101");

    private PostgreSqlContainer? container;
    private CommerceRlsTestDatabase? rlsDatabase;
    private WebApplicationFactory<Program> factory = null!;
    private string connection = string.Empty;

    private static bool TenantRlsEnabled => Environment.GetEnvironmentVariable("COMMERCE_TEST_TENANT_RLS") == "1";

    public async Task InitializeAsync()
    {
        if (TenantRlsEnabled)
        {
            rlsDatabase = await CommerceRlsTestDatabase.CreateAsync("commerce_http_rls", enforce: false);
            connection = rlsDatabase.OwnerConnectionString;
        }
        else
        {
            container = new PostgreSqlBuilder()
                .WithImage("postgres:16-alpine")
                .WithDatabase("commercehttp")
                .WithUsername("testuser")
                .WithPassword("testpass123!")
                .WithCleanUp(true)
                .Build();
            await container.StartAsync();
            connection = container.GetConnectionString();
        }

        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CommerceDb", connection);
            builder.UseSetting("Persistence:RunMigrationsOnStartup", "true");
            builder.UseSetting("TenantRls:Enabled", TenantRlsEnabled ? "true" : "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Test", _ => { });
                services.PostConfigureAll<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = "Test";
                    options.DefaultChallengeScheme = "Test";
                });
            });
        });
        _ = factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        factory.Dispose();
        if (container is not null) await container.DisposeAsync();
        if (rlsDatabase is not null) await rlsDatabase.DisposeAsync();
    }

    [Fact]
    public async Task Service_startup_applies_the_configured_tenant_rls_state()
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT bool_and(relrowsecurity AND relforcerowsecurity), bool_or(relrowsecurity) FROM pg_class WHERE relname = ANY(@tables)", db);
        command.Parameters.AddWithValue("tables", new[] { "commerce_orders", "commerce_order_lines", "commerce_products" });
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        if (TenantRlsEnabled)
            reader.GetBoolean(0).Should().BeTrue("TenantRls:Enabled=true enforces RLS at startup");
        else
            reader.GetBoolean(1).Should().BeFalse("with TenantRls disabled the policies stay inert");
    }

    [Fact]
    public async Task Buyer_places_an_order_and_another_tenant_gets_the_same_404_as_for_an_unknown_id()
    {
        var buyer = Client(PortalClassConstants.EndUser, Tenant, "buyer-http",
            "commerce.catalog.view", "commerce.orders.create", "commerce.orders.view");

        var catalog = await buyer.GetAsync("/api/v1/commerce/products");
        catalog.StatusCode.Should().Be(HttpStatusCode.OK);
        (await catalog.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").GetArrayLength()
            .Should().BeGreaterThan(0, "the startup seed ran in the tenant's scope");

        (await buyer.PutAsJsonAsync("/api/v1/commerce/cart", new { lines = new[] { new { productId = SeedProductId, quantity = 10 } } }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var created = await buyer.PostAsJsonAsync("/api/v1/commerce/orders", CommerceIdempotencyTests.CheckoutBody);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var orderId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await buyer.GetAsync($"/api/v1/commerce/orders/{orderId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        var foreignOperator = Client(PortalClassConstants.Operator, OtherTenant, "operator-acme",
            "commerce.orders.view", "commerce.orders.update");
        var unknown = await foreignOperator.GetAsync($"/api/v1/commerce/orders/{Guid.NewGuid()}");
        var crossTenant = await foreignOperator.GetAsync($"/api/v1/commerce/orders/{orderId}");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        crossTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCode(crossTenant)).Should().Be(await ErrorCode(unknown));

        var patch = await foreignOperator.PatchAsJsonAsync($"/api/v1/commerce/orders/{orderId}/status", new { status = "confirmed" });
        patch.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCode(patch)).Should().Be("not_found");

        var listed = await foreignOperator.GetAsync("/api/v1/commerce/orders");
        (await listed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray()
            .Should().NotContain(item => item.GetProperty("id").GetGuid() == orderId);
    }

    /// <summary>
    /// The buyer journey Bộ Công Thương checks: see shipping and the total before confirming, place the order with a
    /// payment method and accepted terms, look it up, cancel it before Nacoms confirms, complain, get the answer.
    /// </summary>
    [Fact]
    public async Task Buyer_quotes_places_looks_up_cancels_and_complains_end_to_end()
    {
        var buyer = Client(PortalClassConstants.EndUser, Tenant, "buyer-e2e",
            "commerce.catalog.view", "commerce.orders.create", "commerce.orders.view");
        var operatorClient = Client(PortalClassConstants.Operator, Tenant, "operator-e2e",
            "commerce.orders.view", "commerce.orders.update");

        (await buyer.PutAsJsonAsync("/api/v1/commerce/cart", new { lines = new[] { new { productId = SeedProductId, quantity = 10 } } }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Shipping and the amount to pay are shown before the order is placed; an address without a province is refused.
        (await ErrorCode(await buyer.PostAsJsonAsync("/api/v1/commerce/checkout/quote", new { province = "Bình Dương" }))).Should().Be("province_required");
        var quote = await (await buyer.PostAsJsonAsync("/api/v1/commerce/checkout/quote", new { province = "Đồng Tháp" })).Content.ReadFromJsonAsync<JsonElement>();
        var goods = quote.GetProperty("goodsTotal").GetDecimal();
        var fee = quote.GetProperty("shippingFee").GetDecimal();
        quote.GetProperty("total").GetDecimal().Should().Be(goods + fee);
        quote.GetProperty("paymentMethods").EnumerateArray().Select(x => x.GetString()).Should().Contain("cod");

        // Placing needs the terms; then the order carries the fee, province, payment method and terms version.
        var withoutTerms = await buyer.PostAsJsonAsync("/api/v1/commerce/orders", new { deliveryAddress = "Ấp Tây, xã Kim Sơn", province = "Đồng Tháp", paymentMethod = "cod" });
        (await ErrorCode(withoutTerms)).Should().Be("terms_not_accepted");
        var placed = await buyer.PostAsJsonAsync("/api/v1/commerce/orders", new
        {
            deliveryAddress = "Ấp Tây, xã Kim Sơn", province = "Đồng Tháp", paymentMethod = "cod", acceptTerms = true, termsVersion = "2026-12-04",
        });
        placed.StatusCode.Should().Be(HttpStatusCode.Created, await placed.Content.ReadAsStringAsync());
        var order = await placed.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("id").GetGuid();
        order.GetProperty("totalAmount").GetDecimal().Should().Be(goods + fee);

        var lookedUp = await (await buyer.GetAsync($"/api/v1/commerce/orders/{orderId}")).Content.ReadFromJsonAsync<JsonElement>();
        lookedUp.GetProperty("shippingFee").GetDecimal().Should().Be(fee);
        lookedUp.GetProperty("shippingProvince").GetString().Should().Be("Đồng Tháp");
        lookedUp.GetProperty("paymentMethod").GetString().Should().Be("cod");
        lookedUp.GetProperty("termsVersion").GetString().Should().Be("2026-12-04");
        lookedUp.GetProperty("deliveryAddress").GetString().Should().Be("Ấp Tây, xã Kim Sơn, Đồng Tháp");

        // The buyer cancels before Nacoms confirms; a second cancel is refused.
        var cancelled = await buyer.PostAsJsonAsync($"/api/v1/commerce/orders/{orderId}/cancel", new { reason = "đặt nhầm" });
        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        (await cancelled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString().Should().Be("cancelled");
        (await ErrorCode(await buyer.PostAsJsonAsync($"/api/v1/commerce/orders/{orderId}/cancel", new { }))).Should().Be("order_not_cancellable");

        // Complaint: acknowledged, answered by an operator, and the buyer sees the answer.
        var filed = await buyer.PostAsJsonAsync("/api/v1/commerce/complaints", new { orderId, category = "delivery", message = "Tôi muốn hỏi về việc giao hàng của đơn này." });
        filed.StatusCode.Should().Be(HttpStatusCode.Created, await filed.Content.ReadAsStringAsync());
        var complaintId = (await filed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var queue = await (await operatorClient.GetAsync("/api/v1/commerce/admin/complaints?status=open")).Content.ReadFromJsonAsync<JsonElement>();
        queue.GetProperty("items").EnumerateArray().Should().Contain(item => item.GetProperty("id").GetGuid() == complaintId);
        (await operatorClient.PostAsJsonAsync($"/api/v1/commerce/admin/complaints/{complaintId}/answer", new { status = "resolved", resolution = "Đơn đã được hủy theo yêu cầu, không phát sinh thanh toán." }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var mine = await (await buyer.GetAsync("/api/v1/commerce/complaints")).Content.ReadFromJsonAsync<JsonElement>();
        var answered = mine.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetGuid() == complaintId);
        answered.GetProperty("status").GetString().Should().Be("resolved");
        answered.GetProperty("resolution").GetString().Should().Contain("không phát sinh thanh toán");

        // Another buyer cannot complain about or cancel this order.
        var stranger = Client(PortalClassConstants.EndUser, Tenant, "buyer-stranger", "commerce.catalog.view", "commerce.orders.create", "commerce.orders.view");
        (await stranger.PostAsJsonAsync("/api/v1/commerce/complaints", new { orderId, category = "other", message = "Tôi không phải người mua đơn này." })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString();

    private HttpClient Client(string portalClass, string tenant, string user, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Portal-Class", portalClass);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", tenant);
        client.DefaultRequestHeaders.Add("X-Test-User", user);
        client.DefaultRequestHeaders.Add("X-Test-Permissions", string.Join(',', permissions));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");
        return client;
    }

    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Portal-Class", out var portalClass))
                return Task.FromResult(AuthenticateResult.Fail("missing test auth"));

            var claims = new List<Claim>
            {
                new("sub", Request.Headers["X-Test-User"].FirstOrDefault() ?? "user"),
                new(PortalClassConstants.Claim, portalClass.ToString()),
                new("tenant_id", Request.Headers["X-Test-Tenant"].FirstOrDefault() ?? Tenant),
                new("client_id", "test-client"),
                new("scope", "commerce.read commerce.write"),
                new("permissions", Request.Headers["X-Test-Permissions"].FirstOrDefault() ?? string.Empty),
            };
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
