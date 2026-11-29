using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

[Collection("IdentityServiceIntegration")]
public sealed class ZeroTrustEndpointTests(IdentityServiceTestFixture fixture)
{
    private static readonly string Scorecard = $"{IdentityApiRoutes.AdminIam}/zero-trust/scorecard";
    private static readonly string Inventory = $"{IdentityApiRoutes.AdminIam}/zero-trust/access-review-inventory";

    [Fact]
    public async Task Scorecard_and_inventory_are_super_admin_only_and_report_every_metric()
    {
        Assert.NotEqual(HttpStatusCode.OK, (await fixture.AnonymousClient.GetAsync(Scorecard)).StatusCode);

        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var scorecard = await session.GetWithCookiesAsync(Scorecard);
        Assert.Equal(HttpStatusCode.OK, scorecard.StatusCode);
        var body = await scorecard.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(body.GetProperty("overall").GetString(), new[] { "green", "amber", "red" });
        var keys = body.GetProperty("metrics").EnumerateArray().Select(metric => metric.GetProperty("key").GetString()).ToArray();
        foreach (var expected in new[]
                 {
                     "privileged_passkey_coverage", "privileged_passkey_redundancy", "mfa_coverage", "stale_agent_devices",
                     "live_agent_root_grants", "live_break_glass", "overdue_access_reviews", "quarterly_review_coverage",
                     "audit_chain_integrity"
                 })
            Assert.Contains(expected, keys);

        var inventory = await session.GetWithCookiesAsync(Inventory);
        Assert.Equal(HttpStatusCode.OK, inventory.StatusCode);
        var inventoryBody = await inventory.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Matches(@"^\d{4}-Q[1-4]$", inventoryBody.GetProperty("quarter").GetString()!);
        Assert.Equal(JsonValueKind.Array, inventoryBody.GetProperty("privilegedAccounts").ValueKind);
        Assert.Equal(JsonValueKind.Array, inventoryBody.GetProperty("agentRootDevices").ValueKind);
    }

    [Fact]
    public async Task Members_of_operations_groups_are_privileged_and_listed_with_their_passkey_state()
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        var user = new User
        {
            UserName = $"ops-{Guid.NewGuid():N}@test.test", FirstName = "Ops", LastName = "Member", EmailConfirmed = true
        };
        user.Email = user.UserName;
        user.NormalizedEmail = user.Email.ToUpperInvariant();
        user.NormalizedUserName = user.Email.ToUpperInvariant();
        var scopeId = await db.IamScopes.Select(item => item.Id).FirstAsync();
        var group = new IamGroup { Key = $"openship-ops-test-{Guid.NewGuid():N}", DisplayName = "Ops test", ScopeId = scopeId };
        db.Users.Add(user);
        db.IamGroups.Add(group);
        db.IamGroupMemberships.Add(new IamGroupMembership { GroupId = group.Id, UserId = user.Id });
        await db.SaveChangesAsync();

        var policy = new PrivilegedPasskeyPolicy(db, configuration);
        Assert.True(await policy.IsPrivilegedAsync(user.Id));
        Assert.False(await policy.IsPrivilegedAsync(Guid.NewGuid()));
        var listed = Assert.Single(await policy.ListAsync(), account => account.UserId == user.Id);
        Assert.Equal(0, listed.Passkeys);
        Assert.Contains(group.Key, listed.Groups);

        db.PasskeyCredentials.Add(new PasskeyCredential
        {
            UserId = user.Id.ToString(), CredentialId = Guid.NewGuid().ToString("N"), PublicKey = "test"
        });
        await db.SaveChangesAsync();
        Assert.Equal(1, await policy.PasskeyCountAsync(user.Id));
        Assert.Equal(1, Assert.Single(await policy.ListAsync(), account => account.UserId == user.Id).Passkeys);
    }

    [Fact]
    public void Enforced_policy_demands_a_passkey_for_super_admin_step_up()
    {
        static HttpContext Context(string mode, params string[] methods)
        {
            var http = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection()
                    .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                        .AddInMemoryCollection(new Dictionary<string, string?> { [PrivilegedPasskeyPolicy.ModeKey] = mode })
                        .Build())
                    .BuildServiceProvider()
            };
            var claims = methods.Select(method => new Claim("amr", method))
                .Append(new Claim("super_admin", "true"))
                .Append(new Claim("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()));
            http.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
            return http;
        }

        // Warn mode: a one-time code is still an acceptable step-up.
        Assert.Null(StepUpAuthenticationGuard.RequireFreshMfa(Context("Warn", "pwd", "otp")));
        // Enforce mode: a one-time code is refused for a super admin, a passkey is accepted.
        Assert.NotNull(StepUpAuthenticationGuard.RequireFreshMfa(Context("Enforce", "pwd", "otp")));
        Assert.Null(StepUpAuthenticationGuard.RequireFreshMfa(Context("Enforce", "passkey")));
    }
}
