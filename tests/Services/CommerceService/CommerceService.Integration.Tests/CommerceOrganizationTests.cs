using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using His.Hope.Authorization;
using His.Hope.CommerceService.Api;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.CommerceService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class BuyerOrganizationRulesTests
{
    [Theory]
    [InlineData("CÔNG TY TNHH Kinh Doanh Thương Mại Phát Triển Tâm An", "kinh doanh thuong mai phat trien tam an")]
    [InlineData("Công ty Cổ phần MISA", "misa")]
    [InlineData("  Đồng Tháp Foods JSC ", "dong thap foods")]
    [InlineData("", "")]
    public void Company_names_normalize_for_matching(string name, string expected)
    {
        BuyerOrganizationRules.NormalizeCompanyName(name).Should().Be(expected);
    }

    [Fact]
    public void Deferred_terms_need_a_credit_limit()
    {
        var input = new BuyerOrganizationInput("KH-1", "Tâm An", "0109973247", "wholesale", "net30", null, null, null, null);

        BuyerOrganizationRules.Validate(input).Should().ContainKey("creditLimit");
        BuyerOrganizationRules.Validate(input with { CreditLimit = 500_000_000m }).Should().BeEmpty();
        BuyerOrganizationRules.Validate(input with { PaymentTerms = "prepaid" }).Should().BeEmpty();
    }

    [Fact]
    public void Second_threshold_must_be_above_the_first()
    {
        var input = new BuyerOrganizationInput("KH-1", "Tâm An", null, "standard", "prepaid", null, 50m, 40m, null);
        BuyerOrganizationRules.Validate(input).Should().ContainKey("secondApprovalThreshold");
    }

    [Theory]
    [InlineData("active", "suspended", true)]
    [InlineData("suspended", "active", true)]
    [InlineData("closed", "active", false)]
    [InlineData("active", "unknown", false)]
    public void Status_transitions(string current, string requested, bool allowed)
    {
        BuyerOrganizationStatuses.CanTransition(current, requested).Should().Be(allowed);
    }

    [Theory]
    [InlineData("net30", 30)]
    [InlineData("prepaid", 0)]
    [InlineData("cod", 0)]
    public void Due_days_follow_the_terms(string terms, int days)
    {
        BuyerPaymentTerms.DueDays(terms).Should().Be(days);
    }
}

public sealed class CommerceOrganizationPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine").WithDatabase("commerceorg").WithUsername("testuser").WithPassword("testpass123!").WithCleanUp(true).Build();

    private Factory factory = null!;
    private PostgresCommerceOrganizationPersistence store = null!;

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        factory = new Factory(container.GetConnectionString());
        await using var db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        store = new PostgresCommerceOrganizationPersistence(factory);
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    private static BuyerOrganizationSnapshot NewOrganization(string tenant, string code, string taxCode) =>
        new(Guid.Empty, tenant, code, "Công ty " + code, taxCode, BuyerOrganizationStatuses.Pending, "wholesale",
            BuyerPaymentTerms.Prepaid, null, "VND", null, null, "", default, default);

    [Fact]
    public async Task Code_and_tax_code_are_unique_per_tenant()
    {
        (await store.CreateAsync(NewOrganization("t1", "KH-1", "0109973247"))).Should().NotBeNull();
        (await store.CreateAsync(NewOrganization("t1", "KH-1", ""))).Should().BeNull("same code");
        (await store.CreateAsync(NewOrganization("t1", "KH-2", "0109973247"))).Should().BeNull("same tax code");
        (await store.CreateAsync(NewOrganization("t1", "KH-3", ""))).Should().NotBeNull("an empty tax code is not unique");
        (await store.CreateAsync(NewOrganization("t1", "KH-4", ""))).Should().NotBeNull();
        (await store.CreateAsync(NewOrganization("t2", "KH-1", "0109973247"))).Should().NotBeNull("another tenant");
    }

    [Fact]
    public async Task Update_detects_concurrent_edits_and_is_audited()
    {
        var created = (await store.CreateAsync(NewOrganization("t3", "KH-9", "")))!;
        var input = new BuyerOrganizationInput("KH-9", "Tâm An", "0109973247", "distributor", "net30", 300_000_000m, null, null, "0109973247");

        var (saved, error) = await store.UpdateAsync(created.Id, "t3", input, created.UpdatedAt);
        var (_, stale) = await store.UpdateAsync(created.Id, "t3", input with { CreditLimit = 1m }, created.UpdatedAt);

        error.Should().BeNull();
        saved!.PaymentTerms.Should().Be("net30");
        saved.CreditLimit.Should().Be(300_000_000m);
        stale.Should().Be("concurrency_conflict");
        await using var db = factory.CreateDbContext();
        (await db.AuditEvents.Where(x => x.TenantKey == "t3").Select(x => x.Action).ToListAsync())
            .Should().Equal("buyer_organization.created", "buyer_organization.updated");
    }

    [Fact]
    public async Task Activation_needs_a_billing_address_and_defaults_are_exclusive()
    {
        var org = (await store.CreateAsync(NewOrganization("t4", "KH-5", "")))!;
        (await store.SetStatusAsync(org.Id, "t4", "active")).Error.Should().Be("billing_address_required");

        var first = await store.UpsertAddressAsync(new BuyerAddressSnapshot(Guid.Empty, "t4", org.Id, "shipping", "Kho A", "", "", "1 Lê Lợi", "", "HCM", true, true));
        var second = await store.UpsertAddressAsync(new BuyerAddressSnapshot(Guid.Empty, "t4", org.Id, "shipping", "Kho B", "", "", "2 Lê Lợi", "", "HCM", true, true));
        await store.UpsertAddressAsync(new BuyerAddressSnapshot(Guid.Empty, "t4", org.Id, "billing", "Trụ sở", "", "", "3 Lê Lợi", "", "HCM", true, true));

        var addresses = await store.ListAddressesAsync(org.Id, "t4", includeInactive: false);
        addresses.Where(x => x.Kind == "shipping" && x.IsDefault).Select(x => x.Id).Should().Equal(second!.Id);
        addresses.Single(x => x.Id == first!.Id).IsDefault.Should().BeFalse();
        (await store.SetStatusAsync(org.Id, "t4", "active")).Organization!.Status.Should().Be("active");
        (await store.SetStatusAsync(org.Id, "t4", "closed")).Error.Should().BeNull();
        (await store.SetStatusAsync(org.Id, "t4", "active")).Error.Should().Be("invalid_status_transition");
    }

    [Fact]
    public async Task A_person_can_belong_to_several_companies_and_the_last_admin_stays()
    {
        var a = (await store.CreateAsync(NewOrganization("t5", "KH-A", "")))!;
        var b = (await store.CreateAsync(NewOrganization("t5", "KH-B", "")))!;
        await store.UpsertMemberAsync(a.Id, "t5", "agent-1", BuyerMemberRoles.Purchaser, null);
        await store.UpsertMemberAsync(b.Id, "t5", "agent-1", BuyerMemberRoles.Admin, null);
        await store.UpsertMemberAsync(b.Id, "t5", "buyer-2", BuyerMemberRoles.Purchaser, 10_000_000m);

        (await store.ListMembershipsOfUserAsync("t5", "agent-1")).Select(x => x.OrganizationId).Should().BeEquivalentTo([a.Id, b.Id]);
        (await store.RemoveMemberAsync(b.Id, "t5", "agent-1")).Should().Be("last_admin");
        (await store.RemoveMemberAsync(b.Id, "t5", "buyer-2")).Should().BeNull();
        (await store.ListMembersAsync(b.Id, "t5")).Select(x => x.UserId).Should().Equal("agent-1");
        (await store.GetAsync(b.Id, "t5"))!.MemberCount.Should().Be(1);
        (await store.GetAsync(b.Id, "t6")).Should().BeNull("another tenant cannot read it");
    }

    private sealed class Factory(string connectionString) : IDbContextFactory<CommerceDbContext>
    {
        public CommerceDbContext CreateDbContext() => new(new DbContextOptionsBuilder<CommerceDbContext>().UseNpgsql(connectionString).Options);
        public Task<CommerceDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}

public sealed class CommerceOrganizationHttpTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Tenant = "customer-factory-x";
    private readonly WebApplicationFactory<Program> _factory;

    public CommerceOrganizationHttpTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, CommercePortalSecurityTests.TestAuthHandler>("Test", _ => { });
            services.PostConfigureAll<AuthenticationOptions>(options => { options.DefaultAuthenticateScheme = "Test"; options.DefaultChallengeScheme = "Test"; });
        }));

    [Fact]
    public async Task Operator_creates_a_company_adds_members_and_activates_it()
    {
        var client = Client(PortalClassConstants.Operator, "commerce.orders.view", "commerce.customers.manage");

        var created = await client.PostAsJsonAsync("/api/v1/commerce/admin/organizations", new
        {
            code = "KH-0109973247", legalName = "CÔNG TY TNHH TÂM AN", taxCode = "0109973247",
            priceTier = "Wholesale", paymentTerms = "net30", creditLimit = 300_000_000m,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var org = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = org.GetProperty("id").GetGuid();
        org.GetProperty("status").GetString().Should().Be("pending");
        org.GetProperty("priceTier").GetString().Should().Be("wholesale");

        (await client.PutAsJsonAsync($"/api/v1/commerce/admin/organizations/{id}/members/buyer-1", new { role = "admin" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"/api/v1/commerce/admin/organizations/{id}/status", new { status = "active" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await client.PostAsJsonAsync($"/api/v1/commerce/admin/organizations/{id}/addresses",
            new { kind = "billing", label = "Trụ sở", recipient = "", phone = "", line = "Số 60 LK5", ward = "Đại Thanh", province = "Hà Nội", isDefault = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"/api/v1/commerce/admin/organizations/{id}/status", new { status = "active" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var detail = await (await client.GetAsync($"/api/v1/commerce/admin/organizations/{id}")).Content.ReadFromJsonAsync<JsonElement>();
        detail.GetProperty("organization").GetProperty("status").GetString().Should().Be("active");
        detail.GetProperty("members").GetArrayLength().Should().Be(1);
        detail.GetProperty("addresses").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Invalid_company_input_is_rejected()
    {
        var client = Client(PortalClassConstants.Operator, "commerce.customers.manage");
        var response = await client.PostAsJsonAsync("/api/v1/commerce/admin/organizations", new
        {
            code = "KH-X", legalName = "X", taxCode = "123", priceTier = "vip", paymentTerms = "net30",
        });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("taxCode").And.Contain("priceTier").And.Contain("creditLimit");
    }

    [Fact]
    public async Task Buyers_cannot_manage_companies()
    {
        var client = Client(PortalClassConstants.EndUser, "commerce.orders.view", "commerce.customers.manage");
        (await client.GetAsync("/api/v1/commerce/admin/organizations")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync("/api/v1/commerce/admin/organizations", new { code = "K", legalName = "K", priceTier = "standard", paymentTerms = "prepaid" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private HttpClient Client(string portalClass, params string[] permissions)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Portal-Class", portalClass);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", Tenant);
        client.DefaultRequestHeaders.Add("X-Test-User", "operator-1");
        client.DefaultRequestHeaders.Add("X-Test-Permissions", string.Join(',', permissions));
        client.DefaultRequestHeaders.Add("X-Test-Scopes", "commerce.read commerce.write");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test");
        return client;
    }
}
