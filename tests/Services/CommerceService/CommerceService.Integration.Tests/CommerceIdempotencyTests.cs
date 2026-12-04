using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Authorization;
using His.Hope.CommerceService.Api;
using His.Hope.CommerceService.Application;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.Contracts.Commerce;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using FluentAssertions;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceIdempotencyTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Tenant = "customer-factory-x";
    private static readonly Guid ProductId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly RecordingOrders _orders = new();
    private readonly WebApplicationFactory<Program> _factory;

    public CommerceIdempotencyTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, CommercePortalSecurityTests.TestAuthHandler>("Test", _ => { });
            services.PostConfigureAll<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = "Test";
                options.DefaultChallengeScheme = "Test";
            });
            services.AddSingleton<ICommerceOrderPersistence>(_orders);
            services.AddSingleton<ICommerceCartPersistence>(new FullCart());
            services.AddSingleton<ICommerceCatalogPersistence>(new OneProductCatalog());
        }));

    [Fact]
    public void Derived_ids_are_stable_and_scoped_to_operation_tenant_and_user()
    {
        var id = CommerceIdempotency.DeriveId("order", Tenant, "buyer-a", "checkout-0001");

        Assert.Equal(id, CommerceIdempotency.DeriveId("order", Tenant, "buyer-a", "checkout-0001"));
        Assert.NotEqual(id, CommerceIdempotency.DeriveId("order", Tenant, "buyer-b", "checkout-0001"));
        Assert.NotEqual(id, CommerceIdempotency.DeriveId("order", "other-tenant", "buyer-a", "checkout-0001"));
        Assert.NotEqual(id, CommerceIdempotency.DeriveId("rfq", Tenant, "buyer-a", "checkout-0001"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("7f1c2c6e-55a3-4c61-9d3e-0e1f1d7b2a10", true)]
    [InlineData("short", false)]
    [InlineData("has spaces in it", false)]
    public void Key_format_is_validated(string? raw, bool valid)
    {
        Assert.Equal(valid, CommerceIdempotency.TryNormalizeKey(raw, out _));
    }

    [Fact]
    public async Task Repeated_checkout_with_the_same_key_places_one_order()
    {
        var client = CreateClient("buyer-a");
        var key = Guid.NewGuid().ToString();

        var first = await PostOrderAsync(client, key);
        var second = await PostOrderAsync(client, key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("true", second.Headers.GetValues("Idempotent-Replayed").Single());
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var secondId = (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(firstId, secondId);
        Assert.Equal(1, _orders.SaveCount);
    }

    [Fact]
    public async Task Different_keys_place_different_orders()
    {
        var client = CreateClient("buyer-c");

        Assert.Equal(HttpStatusCode.Created, (await PostOrderAsync(client, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostOrderAsync(client, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(2, _orders.SaveCount);
    }

    [Fact]
    public async Task Malformed_key_is_rejected()
    {
        var response = await PostOrderAsync(CreateClient("buyer-d"), "bad key");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _orders.SaveCount);
    }

    [Fact]
    public async Task Checkout_keeps_the_po_number_delivery_address_and_note()
    {
        var client = CreateClient("buyer-po");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commerce/orders")
        {
            Content = JsonContent.Create(new { poNumber = "PO-2026-118", deliveryAddress = "Lô 12 KCN Tân Bình, phường Tây Thạnh", note = "Giao giờ hành chính",
                province = "TP. Hồ Chí Minh", paymentMethod = "cod", acceptTerms = true, termsVersion = "2026-12-04" }),
        };

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("PO-2026-118", body.GetProperty("poNumber").GetString());
        var saved = _orders.Saved.Single(order => order.BuyerUserId == "buyer-po");
        Assert.Equal(new CommerceOrderPurchaseDetails("PO-2026-118", "Lô 12 KCN Tân Bình, phường Tây Thạnh, TP. Hồ Chí Minh", "Giao giờ hành chính"), saved.Purchase);
    }

    [Fact]
    public void Lines_below_the_minimum_order_quantity_are_found()
    {
        var product = new CommerceProductSnapshot(ProductId, Tenant, "MANGO", "Mango", "", 100m, 80m, 10, false, false);
        var cart = new CommerceCartSnapshot(Tenant, "buyer-x", [new CommerceCartLineSnapshot(ProductId, 9)]);

        CommerceOrderAggregate.FindBelowMinimumOrderQuantity(Tenant, cart, [product])!.Sku.Should().Be("MANGO");
        CommerceOrderAggregate.FindBelowMinimumOrderQuantity(Tenant, cart with { Lines = [new CommerceCartLineSnapshot(ProductId, 10)] }, [product])
            .Should().BeNull();
    }

    internal static readonly object CheckoutBody = new
    {
        deliveryAddress = "Ấp Tây, xã Kim Sơn", province = "Đồng Tháp", paymentMethod = "bank_transfer", acceptTerms = true, termsVersion = "2026-12-04",
    };

    private static Task<HttpResponseMessage> PostOrderAsync(HttpClient client, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commerce/orders")
        {
            Content = JsonContent.Create(CheckoutBody),
        };
        request.Headers.TryAddWithoutValidation(CommerceIdempotency.HeaderName, key);
        return client.SendAsync(request);
    }

    private HttpClient CreateClient(string userId)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Portal-Class", PortalClassConstants.EndUser);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", Tenant);
        client.DefaultRequestHeaders.Add("X-Test-User", userId);
        client.DefaultRequestHeaders.Add("X-Test-Permissions", "commerce.orders.create");
        client.DefaultRequestHeaders.Add("X-Test-Scopes", "commerce.read commerce.write");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");
        return client;
    }

    private sealed class RecordingOrders : ICommerceOrderPersistence
    {
        private readonly ConcurrentDictionary<Guid, CommerceOrderSnapshot> _orders = new();
        private int _saveCount;
        public int SaveCount => _saveCount;
        public IEnumerable<CommerceOrderSnapshot> Saved => _orders.Values;

        public Task SaveOrderAndOutboxAsync(CommerceOrderSnapshot order, CommerceOrderPlacedV1 @event, CancellationToken cancellationToken = default)
        {
            if (!_orders.TryAdd(order.Id, order))
                throw new InvalidOperationException("duplicate key");
            Interlocked.Increment(ref _saveCount);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<CommerceOrderView>> GetOrdersAsync(string tenantKey, string? buyerUserId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CommerceOrderView>>([]);

        public Task<CommerceOrderView?> GetOrderAsync(Guid orderId, string tenantKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(_orders.TryGetValue(orderId, out var o) && o.TenantKey == tenantKey
                ? new CommerceOrderView(o.Id, o.TenantKey, o.BuyerUserId, o.Status, o.TotalAmount, o.CreatedAt, o.Lines)
                : null);

        public Task<CommerceOrderView?> UpdateOrderStatusAsync(Guid orderId, string tenantKey, string status, string expectedCurrentStatus, string? actorUserId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<CommerceOrderView?>(null);
    }

    /// <summary>The cart is never emptied, so a replay would price and place a second order.</summary>
    private sealed class FullCart : ICommerceCartPersistence
    {
        public Task<CommerceCartSnapshot> GetCartAsync(string tenantKey, string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CommerceCartSnapshot(tenantKey, userId, [new CommerceCartLineSnapshot(ProductId, 3)]));

        public Task SaveCartAsync(CommerceCartSnapshot cart, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class OneProductCatalog : ICommerceCatalogPersistence
    {
        public Task<IReadOnlyList<CommerceProductSnapshot>> GetProductsAsync(string tenantKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CommerceProductSnapshot>>(
                [new CommerceProductSnapshot(ProductId, tenantKey, "MANGO", "Mango", "", 100m, 80m, 1, false, false)]);

        public Task SaveProductsAsync(IReadOnlyList<CommerceProductSnapshot> products, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
