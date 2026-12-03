using System.Net;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// The two manufacturing SPAs move from OpenShip-provisioned clients to named clients created by
/// migration 20261203090000. The rows must be valid OpenIddict public PKCE clients (OpenIddict
/// reads them and accepts a pushed authorization request), the operator portal alone gets
/// hishop:admin, and re-running the SQL never duplicates a client.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class NamedManufacturingPortalClientsMigrationTests(IdentityServiceTestFixture fixture)
{
    private const string MigrationId = "20261203090000_AddNamedManufacturingPortalClients";

    [Theory]
    [InlineData("manufacturing-app", "https://operator.nacoms.com.vn", true)]
    [InlineData("manufacturing-buyer-app", "https://web.nacoms.com.vn", false)]
    public async Task Migration_creates_a_public_pkce_client_that_can_push_an_authorization_request(
        string clientId, string origin, bool admin)
    {
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Contains(MigrationId, await db.Database.GetAppliedMigrationsAsync());

        // Idempotent: a second run (or a client created earlier by the seeder) adds nothing.
        // ExecuteSqlRaw treats braces as format placeholders; the SQL holds a literal '{}'.
        await db.Database.ExecuteSqlRawAsync(AddNamedManufacturingPortalClients.UpSql.Replace("{", "{{").Replace("}", "}}"));
        Assert.Equal(1, await db.OpenIddictApplications.CountAsync(application => application.ClientId == clientId));

        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var application = await applications.FindByClientIdAsync(clientId);
        Assert.NotNull(application);
        Assert.Equal(OpenIddictConstants.ClientTypes.Public, await applications.GetClientTypeAsync(application!));
        Assert.True(await applications.HasRequirementAsync(application!, OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange));
        Assert.Contains($"{origin}/auth/callback", await applications.GetRedirectUrisAsync(application!));
        Assert.Contains($"{origin}/auth/login", await applications.GetPostLogoutRedirectUrisAsync(application!));
        Assert.True(await applications.HasPermissionAsync(application!, OpenIddictConstants.Permissions.Endpoints.Authorization));
        Assert.True(await applications.HasPermissionAsync(application!, OpenIddictConstants.Permissions.Endpoints.EndSession));
        Assert.True(await applications.HasPermissionAsync(application!, OpenIddictConstants.Permissions.Prefixes.Scope + "hishop:permissions"));
        Assert.Equal(admin, await applications.HasPermissionAsync(application!, OpenIddictConstants.Permissions.Prefixes.Scope + "hishop:admin"));

        var scopes = admin
            ? "openid profile email roles hishop:permissions hishop:admin"
            : "openid profile email roles hishop:permissions";
        using var push = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.OidcPushedAuthorization)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["response_type"] = "code",
                ["redirect_uri"] = $"{origin}/auth/callback",
                ["scope"] = scopes,
                ["state"] = "state-123",
                ["nonce"] = "nonce-123",
                ["code_challenge"] = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
                ["code_challenge_method"] = "S256",
            }),
        };
        var response = await fixture.AnonymousClient.SendAsync(push);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        Assert.StartsWith("urn:", document.RootElement.GetProperty("request_uri").GetString());
    }
}
