using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using His.Hope.Authorization;
using His.Hope.CommerceService.Api;
using His.Hope.CommerceService.Application.Orders;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CommerceService.Integration.Tests;

/// <summary>
/// The price tier decides the unit price a buyer pays, so only an operator may change it.
/// </summary>
public sealed class CommerceBuyerPricingSecurityTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Tenant = "customer-factory-x";
    private readonly RecordingProfiles _profiles = new();
    private readonly WebApplicationFactory<Program> _factory;

    public CommerceBuyerPricingSecurityTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, CommercePortalSecurityTests.TestAuthHandler>("Test", _ => { });
            services.PostConfigureAll<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = "Test";
                options.DefaultChallengeScheme = "Test";
            });
            services.AddSingleton<ICommerceProfilePersistence>(_profiles);
        }));

    [Fact]
    public async Task Buyer_profile_update_ignores_a_price_tier_in_the_body()
    {
        var client = CreateClient(PortalClassConstants.EndUser, "buyer-a", ["commerce.profile.manage"]);

        var response = await client.PutAsJsonAsync("/api/v1/commerce/profile", new
        {
            displayName = "Mai",
            phone = "0900000000",
            companyName = "Mai Foods",
            priceTier = "distributor",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("standard", _profiles.Get(Tenant, "buyer-a")!.PriceTier);
    }

    [Fact]
    public async Task Buyer_profile_update_keeps_the_tier_an_operator_set()
    {
        await _profiles.SaveProfileAsync(new CommerceProfileSnapshot(Tenant, "buyer-w", "W", "w@example.com", "", "", "wholesale"));
        var client = CreateClient(PortalClassConstants.EndUser, "buyer-w", ["commerce.profile.manage"]);

        var response = await client.PutAsJsonAsync("/api/v1/commerce/profile", new
        {
            displayName = "W",
            phone = "",
            companyName = "W Co",
            priceTier = "distributor",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("wholesale", _profiles.Get(Tenant, "buyer-w")!.PriceTier);
    }

    [Theory]
    [InlineData("0312345678", true)]
    [InlineData("0312345678-001", true)]
    [InlineData("001203004567", true)] // CCCD of a business household
    [InlineData("01201689656", false)]
    [InlineData("12345", false)]
    [InlineData("0312345678001", false)]
    public async Task Buyer_profile_validates_the_tax_code(string taxCode, bool accepted)
    {
        var userId = "buyer-mst-" + taxCode;
        var client = CreateClient(PortalClassConstants.EndUser, userId, ["commerce.profile.manage"]);

        var response = await client.PutAsJsonAsync("/api/v1/commerce/profile", new
        {
            displayName = "Mai",
            phone = "",
            companyName = "Mai Foods",
            taxCode,
            companyAddress = "12 Lê Lợi, Q1",
        });

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest, response.StatusCode);
        if (accepted)
        {
            Assert.Equal(taxCode, _profiles.Get(Tenant, userId)!.TaxCode);
            Assert.Equal("12 Lê Lợi, Q1", _profiles.Get(Tenant, userId)!.CompanyAddress);
        }
    }

    [Fact]
    public async Task Buyer_cannot_call_the_operator_price_tier_endpoint()
    {
        var client = CreateClient(PortalClassConstants.EndUser, "buyer-a", ["commerce.profile.manage", "commerce.orders.update"]);

        var response = await client.PutAsJsonAsync("/api/v1/commerce/admin/customers/buyer-a/price-tier", new { priceTier = "distributor" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(_profiles.Get(Tenant, "buyer-a"));
    }

    [Fact]
    public async Task Operator_sets_a_buyer_price_tier()
    {
        var client = CreateClient(PortalClassConstants.Operator, "operator-1", ["commerce.customers.manage"]);

        var response = await client.PutAsJsonAsync("/api/v1/commerce/admin/customers/buyer-b/price-tier", new { priceTier = "Wholesale" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("wholesale", _profiles.Get(Tenant, "buyer-b")!.PriceTier);
    }

    [Fact]
    public async Task Operator_price_tier_rejects_an_unknown_tier()
    {
        var client = CreateClient(PortalClassConstants.Operator, "operator-1", ["commerce.customers.manage"]);

        var response = await client.PutAsJsonAsync("/api/v1/commerce/admin/customers/buyer-c/price-tier", new { priceTier = "vip" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(_profiles.Get(Tenant, "buyer-c"));
    }

    private HttpClient CreateClient(string portalClass, string userId, IEnumerable<string> permissions)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Portal-Class", portalClass);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", Tenant);
        client.DefaultRequestHeaders.Add("X-Test-User", userId);
        client.DefaultRequestHeaders.Add("X-Test-Permissions", string.Join(',', permissions));
        client.DefaultRequestHeaders.Add("X-Test-Scopes", "commerce.read commerce.write");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");
        return client;
    }

    private sealed class RecordingProfiles : ICommerceProfilePersistence
    {
        private readonly ConcurrentDictionary<(string, string), CommerceProfileSnapshot> _rows = new();

        public CommerceProfileSnapshot? Get(string tenantKey, string userId) =>
            _rows.TryGetValue((tenantKey, userId), out var row) ? row : null;

        public Task<CommerceProfileSnapshot> GetProfileAsync(string tenantKey, string userId, string fallbackEmail, CancellationToken cancellationToken = default) =>
            Task.FromResult(Get(tenantKey, userId)
                ?? new CommerceProfileSnapshot(tenantKey, userId, fallbackEmail.Split('@')[0], fallbackEmail, "", "", "standard"));

        public Task SaveProfileAsync(CommerceProfileSnapshot profile, CancellationToken cancellationToken = default)
        {
            _rows[(profile.TenantKey, profile.UserId)] = profile;
            return Task.CompletedTask;
        }
    }
}
