using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using His.Hope.Authorization;
using His.Hope.CommerceService.Api;
using His.Hope.CommerceService.Application.Organizations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceBuyerInvitationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Tenant = "customer-factory-x";
    private readonly FakeProvisioner _provisioner = new();
    private readonly WebApplicationFactory<Program> _factory;

    public CommerceBuyerInvitationTests(WebApplicationFactory<Program> factory) =>
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Commerce:Organizations:Enabled", "true");
            builder.UseSetting("Commerce:Organizations:MembershipCacheSeconds", "0");
            builder.ConfigureServices(services =>
            {
                services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, CommercePortalSecurityTests.TestAuthHandler>("Test", _ => { });
                services.PostConfigureAll<AuthenticationOptions>(o => { o.DefaultAuthenticateScheme = "Test"; o.DefaultChallengeScheme = "Test"; });
                services.AddSingleton<ICommerceBuyerAccountProvisioner>(_provisioner);
            });
        });

    private async Task<Guid> CompanyAsync(string adminUserId)
    {
        var store = _factory.Services.GetRequiredService<ICommerceOrganizationPersistence>();
        var org = (await store.CreateAsync(new BuyerOrganizationSnapshot(Guid.Empty, Tenant, "KH-" + Guid.NewGuid().ToString("N")[..6], "Tâm An", "0109973247".Substring(0, 10),
            "pending", "standard", "prepaid", null, "VND", null, null, "", default, default)))
            ?? (await store.CreateAsync(new BuyerOrganizationSnapshot(Guid.Empty, Tenant, "KH-" + Guid.NewGuid().ToString("N")[..6], "Tâm An", "",
                "pending", "standard", "prepaid", null, "VND", null, null, "", default, default)))!;
        await store.UpsertAddressAsync(new BuyerAddressSnapshot(Guid.Empty, Tenant, org.Id, "billing", "HQ", "", "", "1 Street", "", "", true, true));
        await store.SetStatusAsync(org.Id, Tenant, "active");
        await store.UpsertMemberAsync(org.Id, Tenant, adminUserId, "admin", null);
        return org.Id;
    }

    [Fact]
    public async Task An_operator_invites_a_new_person_who_joins_with_the_role()
    {
        var org = await CompanyAsync("admin-op");
        var operatorClient = Client(PortalClassConstants.Operator, "operator-1", "commerce.customers.manage", "commerce.orders.view");

        var response = await operatorClient.PostAsJsonAsync($"/api/v1/commerce/admin/organizations/{org}/invitations",
            new { email = "lan@taman.vn", displayName = "Nguyễn Lan", role = "approver", spendingLimit = 50_000_000m });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var members = await _factory.Services.GetRequiredService<ICommerceOrganizationPersistence>().ListMembersAsync(org, Tenant);
        members.Should().Contain(m => m.UserId == "user:lan@taman.vn" && m.Role == "approver" && m.SpendingLimit == 50_000_000m);
        _provisioner.Calls.Should().Contain(c => c.Email == "lan@taman.vn" && c.Company == "Tâm An");
    }

    [Fact]
    public async Task A_company_admin_invites_into_their_own_company_but_a_purchaser_cannot()
    {
        var org = await CompanyAsync("admin-a");
        await _factory.Services.GetRequiredService<ICommerceOrganizationPersistence>().UpsertMemberAsync(org, Tenant, "purchaser-a", "purchaser", null);

        var adminWithoutMfa = Client(PortalClassConstants.EndUser, "admin-a", "commerce.profile.manage");
        var refused = await Send(adminWithoutMfa, org, new { email = "minh@taman.vn", role = "purchaser" });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("mfa_required");

        var adminWithMfa = Client(PortalClassConstants.EndUser, "admin-a", "commerce.profile.manage");
        adminWithMfa.DefaultRequestHeaders.Add("X-Test-Amr", "pwd,otp");
        var asAdmin = await Send(adminWithMfa, org, new { email = "minh@taman.vn", role = "purchaser" });
        var asPurchaser = await Send(Client(PortalClassConstants.EndUser, "purchaser-a", "commerce.profile.manage"), org, new { email = "x@taman.vn", role = "admin" });

        asAdmin.StatusCode.Should().Be(HttpStatusCode.OK);
        asPurchaser.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _provisioner.Calls.Should().NotContain(c => c.Email == "x@taman.vn");
    }

    [Fact]
    public async Task An_identity_failure_adds_nobody()
    {
        var org = await CompanyAsync("admin-b");
        _provisioner.FailNextWith = "identity_unavailable";
        var response = await Client(PortalClassConstants.Operator, "operator-1", "commerce.customers.manage")
            .PostAsJsonAsync($"/api/v1/commerce/admin/organizations/{org}/invitations", new { email = "fail@taman.vn", role = "viewer" });

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        (await _factory.Services.GetRequiredService<ICommerceOrganizationPersistence>().ListMembersAsync(org, Tenant)).Should().ContainSingle();
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, Guid org, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commerce/organization/invitations") { Content = JsonContent.Create(body) };
        request.Headers.Add(CommerceBuyerContextResolver.HeaderName, org.ToString());
        return client.SendAsync(request);
    }

    private HttpClient Client(string portalClass, string userId, params string[] permissions)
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

    private sealed class FakeProvisioner : ICommerceBuyerAccountProvisioner
    {
        public List<(string Email, string Company)> Calls { get; } = [];
        public string? FailNextWith { get; set; }

        public Task<(ProvisionedBuyerAccount? Account, string? Error)> ProvisionAsync(string email, string? displayName, string companyName, CancellationToken cancellationToken)
        {
            if (FailNextWith is { } error)
            {
                FailNextWith = null;
                return Task.FromResult<(ProvisionedBuyerAccount?, string?)>((null, error));
            }
            lock (Calls) Calls.Add((email, companyName));
            return Task.FromResult<(ProvisionedBuyerAccount?, string?)>((new ProvisionedBuyerAccount("user:" + email, true, true), null));
        }
    }
}
