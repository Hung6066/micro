using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using His.Hope.Authorization;
using His.Hope.CommerceService.Api;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.Contracts.Commerce;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CommerceService.Integration.Tests;

/// <summary>Buyer requests with Commerce:Organizations:Enabled on (step 4 of the buyer company design).</summary>
public sealed class CommerceBuyerContextTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Tenant = "customer-factory-x";
    private static readonly Guid ProductId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private readonly Orders _orders = new();
    private readonly Carts _carts = new();
    private readonly WebApplicationFactory<Program> _factory;

    public CommerceBuyerContextTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Commerce:Organizations:Enabled", "true");
            builder.UseSetting("Commerce:Organizations:MembershipCacheSeconds", "0");
            builder.ConfigureServices(services =>
            {
                services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, CommercePortalSecurityTests.TestAuthHandler>("Test", _ => { });
                services.PostConfigureAll<AuthenticationOptions>(o => { o.DefaultAuthenticateScheme = "Test"; o.DefaultChallengeScheme = "Test"; });
                services.AddSingleton<ICommerceOrderPersistence>(_orders);
                services.AddSingleton<ICommerceCartPersistence>(_carts);
                services.AddSingleton<ICommerceCatalogPersistence>(new Catalog());
            });
        });

    private async Task<(Guid A, Guid B, Guid Inactive)> SeedAsync()
    {
        var store = _factory.Services.GetRequiredService<ICommerceOrganizationPersistence>();
        async Task<Guid> Org(string code, string tier, bool active)
        {
            var org = (await store.CreateAsync(new BuyerOrganizationSnapshot(Guid.Empty, Tenant, code + Guid.NewGuid().ToString("N")[..6], code, "", "pending", tier, "prepaid", null, "VND", null, null, "", default, default)))!;
            if (active)
            {
                await store.UpsertAddressAsync(new BuyerAddressSnapshot(Guid.Empty, Tenant, org.Id, "billing", "HQ", "", "", "1 Street", "", "", true, true));
                await store.SetStatusAsync(org.Id, Tenant, "active");
            }
            return org.Id;
        }
        var a = await Org("A", "wholesale", true);
        var b = await Org("B", "distributor", true);
        var inactive = await Org("C", "standard", false);
        await store.UpsertMemberAsync(a, Tenant, "agent", "purchaser", null);
        await store.UpsertMemberAsync(b, Tenant, "agent", "admin", null);
        await store.UpsertMemberAsync(a, Tenant, "viewer", "viewer", null);
        await store.UpsertMemberAsync(inactive, Tenant, "pending-buyer", "admin", null);
        await store.UpsertAddressAsync(new BuyerAddressSnapshot(Guid.Empty, Tenant, a, "shipping", "Kho Bình Dương", "Chị Lan", "0909", "KCN VSIP", "phường Thuận An", "TP. Hồ Chí Minh", true, true));
        return (a, b, inactive);
    }

    [Fact]
    public async Task A_person_in_several_companies_must_say_which_one()
    {
        var (a, _, _) = await SeedAsync();
        var client = Client("agent");

        (await client.GetAsync("/api/v1/commerce/orders")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(client, HttpMethod.Get, "/api/v1/commerce/orders", Guid.NewGuid().ToString())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Send(client, HttpMethod.Get, "/api/v1/commerce/orders", a.ToString())).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send(client, HttpMethod.Get, "/api/v1/commerce/orders", "personal")).StatusCode.Should().Be(HttpStatusCode.OK);

        var picker = await (await client.GetAsync("/api/v1/commerce/me/organizations")).Content.ReadFromJsonAsync<JsonElement>();
        picker.GetProperty("enabled").GetBoolean().Should().BeTrue();
        picker.GetProperty("items").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Orders_follow_the_company_its_prices_and_its_cart()
    {
        var (a, b, _) = await SeedAsync();
        var client = Client("agent");
        await Send(client, HttpMethod.Put, "/api/v1/commerce/cart", a.ToString(), new { lines = new[] { new { productId = ProductId, quantity = 2 } } });
        await Send(client, HttpMethod.Put, "/api/v1/commerce/cart", b.ToString(), new { lines = new[] { new { productId = ProductId, quantity = 5 } } });

        var detail = await (await Send(client, HttpMethod.Get, "/api/v1/commerce/organization", a.ToString())).Content.ReadFromJsonAsync<JsonElement>();
        var shippingId = detail.GetProperty("addresses").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "shipping").GetProperty("id").GetGuid();

        var placedA = await Send(client, HttpMethod.Post, "/api/v1/commerce/orders", a.ToString(), new { shippingAddressId = shippingId, poNumber = "PO-A", province = "Đồng Tháp", paymentMethod = "bank_transfer", acceptTerms = true, termsVersion = "2026-12-04" });
        placedA.StatusCode.Should().Be(HttpStatusCode.Created);
        var placedB = await Send(client, HttpMethod.Post, "/api/v1/commerce/orders", b.ToString(), CommerceIdempotencyTests.CheckoutBody);
        placedB.StatusCode.Should().Be(HttpStatusCode.Created);

        var orderA = _orders.Saved.Single(o => o.OrganizationId == a);
        orderA.Lines.Single().Quantity.Should().Be(2, "company A's cart");
        orderA.Lines.Single().UnitPrice.Should().Be(80m, "A buys at wholesale");
        orderA.Purchase!.DeliveryAddress.Should().Contain("KCN VSIP").And.Contain("Chị Lan");
        var orderB = _orders.Saved.Single(o => o.OrganizationId == b);
        orderB.Lines.Single().Quantity.Should().Be(5);
        orderB.Lines.Single().UnitPrice.Should().Be(74m, "B buys at distributor (80 x 0.92 = 73.6, rounded)");

        var listA = await (await Send(client, HttpMethod.Get, "/api/v1/commerce/orders", a.ToString())).Content.ReadFromJsonAsync<JsonElement>();
        listA.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).Should().Equal(orderA.Id);
        var personal = await (await Send(client, HttpMethod.Get, "/api/v1/commerce/orders", "personal")).Content.ReadFromJsonAsync<JsonElement>();
        personal.GetProperty("items").GetArrayLength().Should().Be(0, "company orders are not personal orders");
        (await Send(client, HttpMethod.Get, $"/api/v1/commerce/orders/{orderA.Id}", b.ToString())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Viewers_and_inactive_companies_cannot_order()
    {
        var (a, _, inactive) = await SeedAsync();

        (await Send(Client("viewer"), HttpMethod.Post, "/api/v1/commerce/orders", a.ToString(), new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Send(Client("pending-buyer"), HttpMethod.Post, "/api/v1/commerce/orders", inactive.ToString(), new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Send(Client("viewer"), HttpMethod.Get, "/api/v1/commerce/orders", a.ToString())).StatusCode.Should().Be(HttpStatusCode.OK, "viewers still see the company's orders");
    }

    [Fact]
    public async Task A_person_without_a_company_buys_personally()
    {
        await SeedAsync();
        var client = Client("retail-buyer");
        await client.PutAsJsonAsync("/api/v1/commerce/cart", new { lines = new[] { new { productId = ProductId, quantity = 1 } } });

        var placed = await client.PostAsJsonAsync("/api/v1/commerce/orders", CommerceIdempotencyTests.CheckoutBody);
        placed.StatusCode.Should().Be(HttpStatusCode.Created, await placed.Content.ReadAsStringAsync());

        var order = _orders.Saved.Single(o => o.BuyerUserId == "retail-buyer");
        order.OrganizationId.Should().BeNull();
        order.Lines.Single().UnitPrice.Should().Be(100m, "retail price");
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, string organization, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add(CommerceBuyerContextResolver.HeaderName, organization);
        if (body is not null) request.Content = JsonContent.Create(body);
        return client.SendAsync(request);
    }

    private HttpClient Client(string userId)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Portal-Class", PortalClassConstants.EndUser);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", Tenant);
        client.DefaultRequestHeaders.Add("X-Test-User", userId);
        client.DefaultRequestHeaders.Add("X-Test-Permissions", "commerce.orders.create,commerce.orders.view,commerce.catalog.view");
        client.DefaultRequestHeaders.Add("X-Test-Scopes", "commerce.read commerce.write");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");
        return client;
    }

    private sealed class Orders : ICommerceOrderPersistence
    {
        private readonly ConcurrentDictionary<Guid, CommerceOrderSnapshot> _rows = new();
        public IEnumerable<CommerceOrderSnapshot> Saved => _rows.Values;

        public Task SaveOrderAndOutboxAsync(CommerceOrderSnapshot order, CommerceOrderPlacedV1 @event, CancellationToken cancellationToken = default)
        { _rows[order.Id] = order; return Task.CompletedTask; }

        private static CommerceOrderView View(CommerceOrderSnapshot o) =>
            new(o.Id, o.TenantKey, o.BuyerUserId, o.Status, o.TotalAmount, o.CreatedAt, o.Lines, "", null, null, o.Currency, o.VatRate, o.VatAmount, o.Purchase, o.OrganizationId);

        public Task<IReadOnlyList<CommerceOrderView>> GetOrdersAsync(string tenantKey, string? buyerUserId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CommerceOrderView>>(_rows.Values.Where(o => o.TenantKey == tenantKey && (buyerUserId is null || o.BuyerUserId == buyerUserId)).Select(View).ToArray());

        public Task<CommerceOrderView?> GetOrderAsync(Guid orderId, string tenantKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(_rows.TryGetValue(orderId, out var o) && o.TenantKey == tenantKey ? View(o) : null);

        public Task<CommerceOrderView?> UpdateOrderStatusAsync(Guid orderId, string tenantKey, string status, string expectedCurrentStatus, string? actorUserId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<CommerceOrderView?>(null);
    }

    private sealed class Carts : ICommerceCartPersistence
    {
        private readonly ConcurrentDictionary<(string, string), CommerceCartSnapshot> _rows = new();
        public Task<CommerceCartSnapshot> GetCartAsync(string tenantKey, string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_rows.TryGetValue((tenantKey, userId), out var cart) ? cart : new CommerceCartSnapshot(tenantKey, userId, []));
        public Task SaveCartAsync(CommerceCartSnapshot cart, CancellationToken cancellationToken = default)
        { _rows[(cart.TenantKey, cart.UserId)] = cart; return Task.CompletedTask; }
    }

    private sealed class Catalog : ICommerceCatalogPersistence
    {
        public Task<IReadOnlyList<CommerceProductSnapshot>> GetProductsAsync(string tenantKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CommerceProductSnapshot>>([new CommerceProductSnapshot(ProductId, tenantKey, "MANGO", "Mango", "", 100m, 80m, 1, false, false)]);
        public Task SaveProductsAsync(IReadOnlyList<CommerceProductSnapshot> products, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
