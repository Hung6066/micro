using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Encodings.Web;
using His.Hope.Authorization;
using His.Hope.CommerceService.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommercePortalSecurityTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public CommercePortalSecurityTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.AddAuthentication("Test")
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });
                services.PostConfigureAll<AuthenticationOptions>(options =>
                {
                    options.DefaultAuthenticateScheme = "Test";
                    options.DefaultChallengeScheme = "Test";
                });
            });
        });

    [Fact]
    public async Task Buyer_catalog_rejects_operator_portal_class()
    {
        var client = CreateClient(PortalClassConstants.Operator, "customer-factory-x", ["commerce.read", "commerce.catalog.view"]);
        var response = await client.GetAsync("/api/v1/commerce/products");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("forbidden", problem.GetProperty("errorCode").GetString());
        Assert.Equal(403, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Buyer_catalog_accepts_end_user_portal_class()
    {
        var client = CreateClient(PortalClassConstants.EndUser, "customer-factory-x", ["commerce.read", "commerce.catalog.view"]);
        var response = await client.GetAsync("/api/v1/commerce/products");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Storefront_catalog_is_anonymous_and_shows_only_the_retail_price()
    {
        var client = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<His.Hope.CommerceService.Application.Orders.ICommerceCatalogPersistence, StorefrontCatalog>()))
            .CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/commerce/public/products");
        request.Headers.Add("X-HisHope-Tenant", "manufacturing");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var items = body.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal("Mango", Assert.Single(items).GetProperty("name").GetString());
        Assert.Equal(120000m, items[0].GetProperty("listUnitPrice").GetDecimal());
        foreach (var item in items)
        {
            Assert.True(item.GetProperty("listUnitPrice").GetDecimal() > 0);
            Assert.False(item.TryGetProperty("wholesaleUnitPrice", out _));
            Assert.False(item.TryGetProperty("effectiveUnitPrice", out _));
            Assert.False(item.TryGetProperty("tenantKey", out _));
        }

        using var detail = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/commerce/public/products/{items[0].GetProperty("id").GetString()}");
        detail.Headers.Add("X-HisHope-Tenant", "manufacturing");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(detail)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("target-tenant")]
    [InlineData("customer-factory-x")] // pilot customer tenant: no public storefront
    public async Task Storefront_catalog_is_hidden_for_tenants_without_a_storefront(string? tenant)
    {
        var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/commerce/public/products");
        if (tenant is not null)
            request.Headers.Add("X-HisHope-Tenant", tenant);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Operator_status_update_rejects_end_user_portal_class()
    {
        var client = CreateClient(PortalClassConstants.EndUser, "customer-factory-x", ["commerce.write", "commerce.orders.update"]);
        var payload = new StringContent("{\"status\":\"confirmed\"}", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PatchAsync("/api/v1/commerce/orders/00000000-0000-0000-0000-000000000001/status", payload);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Buyer_cart_empty_uses_shared_problem_details_contract()
    {
        var client = CreateClient(
            PortalClassConstants.EndUser,
            "customer-factory-x",
            ["commerce.write", "commerce.orders.create"]);

        var response = await client.PostAsync("/api/v1/commerce/orders", content: null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cart_empty", problem.GetProperty("errorCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("correlationId").GetString()));
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Missing_order_uses_shared_problem_details_contract()
    {
        var client = CreateClient(
            PortalClassConstants.EndUser,
            "customer-factory-x",
            ["commerce.read", "commerce.orders.view"]);

        var response = await client.GetAsync("/api/v1/commerce/orders/00000000-0000-0000-0000-000000000099");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("not_found", problem.GetProperty("errorCode").GetString());
        Assert.Equal(404, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Cross_tenant_write_denial_uses_shared_problem_details_contract()
    {
        var client = CreateClient(
            PortalClassConstants.Operator,
            "source-tenant",
            ["commerce.read", "commerce.orders.view", "commerce.orders.update"]);

        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            "/api/v1/commerce/orders/00000000-0000-0000-0000-000000000001/status");
        request.Headers.Add("X-HisHope-Tenant", "target-tenant");
        request.Content = JsonContent.Create(new { status = "confirmed" });
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("support_elevation_required", problem.GetProperty("errorCode").GetString());
        Assert.Equal(403, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task Cross_tenant_write_with_an_unverified_elevation_id_is_denied()
    {
        var client = CreateClient(
            PortalClassConstants.Operator,
            "source-tenant",
            ["commerce.read", "commerce.orders.view", "commerce.orders.update"]);

        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            "/api/v1/commerce/orders/00000000-0000-0000-0000-000000000001/status");
        request.Headers.Add("X-HisHope-Tenant", "target-tenant");
        // Any GUID used to pass; only an elevation IdentityService approved may unlock the write.
        request.Headers.Add("X-Support-Elevation-Id", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(new { status = "confirmed" });
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("support_elevation_invalid", problem.GetProperty("errorCode").GetString());
    }

    private HttpClient CreateClient(string portalClass, string tenantId, IEnumerable<string> permissions)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Portal-Class", portalClass);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", tenantId);
        client.DefaultRequestHeaders.Add("X-Test-Permissions", string.Join(',', permissions));
        client.DefaultRequestHeaders.Add("X-Test-Scopes", "commerce.read commerce.write");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");
        return client;
    }

    /// <summary>One active product, one inactive one, and one of another tenant.</summary>
    private sealed class StorefrontCatalog : His.Hope.CommerceService.Application.Orders.ICommerceCatalogPersistence
    {
        public Task<IReadOnlyList<His.Hope.CommerceService.Application.Orders.CommerceProductSnapshot>> GetProductsAsync(
            string tenantKey, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<His.Hope.CommerceService.Application.Orders.CommerceProductSnapshot>>(
                new His.Hope.CommerceService.Application.Orders.CommerceProductSnapshot[]
                {
                    new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "manufacturing", "MANGO", "Mango", "", 120000m, 90000m, 10, true, true),
                    new(Guid.NewGuid(), "manufacturing", "OLD", "Old", "", 1m, 1m, 1, false, false, IsActive: false),
                    new(Guid.NewGuid(), "target-tenant", "OTHER", "Other", "", 1m, 1m, 1, false, false),
                }.Where(product => product.TenantKey == tenantKey).ToArray());

        public Task SaveProductsAsync(
            IReadOnlyList<His.Hope.CommerceService.Application.Orders.CommerceProductSnapshot> products,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    internal sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public TestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Portal-Class", out var portalClass))
                return Task.FromResult(AuthenticateResult.Fail("missing test auth"));

            var tenant = Request.Headers["X-Test-Tenant"].FirstOrDefault() ?? "customer-factory-x";
            var permissions = Request.Headers["X-Test-Permissions"].FirstOrDefault() ?? string.Empty;
            var scopes = Request.Headers["X-Test-Scopes"].FirstOrDefault() ?? string.Empty;

            var claims = new List<Claim>
            {
                new("sub", Request.Headers["X-Test-User"].FirstOrDefault() ?? Guid.NewGuid().ToString()),
                new(PortalClassConstants.Claim, portalClass.ToString()),
                new("tenant_id", tenant),
                new("client_id", "test-client"),
                new("scope", scopes),
                new("permissions", permissions),
            };
            foreach (var method in (Request.Headers["X-Test-Amr"].FirstOrDefault() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                claims.Add(new Claim("amr", method));

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
