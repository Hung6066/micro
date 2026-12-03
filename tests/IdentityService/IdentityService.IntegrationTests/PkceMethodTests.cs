using System.Net;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// PKCE is required for every client and only S256 is accepted: with "plain" the challenge is
/// the verifier, so it would protect nothing once the authorization request is seen.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class PkceMethodTests(IdentityServiceTestFixture fixture)
{
    private const string RedirectUri = "https://pkce-client.example.test/callback";

    [Fact]
    public async Task Discovery_advertises_only_S256()
    {
        using var document = JsonDocument.Parse(
            await fixture.AnonymousClient.GetStringAsync("/.well-known/openid-configuration"));
        var methods = document.RootElement.GetProperty("code_challenge_methods_supported")
            .EnumerateArray().Select(method => method.GetString()).ToArray();
        Assert.Equal(new[] { "S256" }, methods);
    }

    [Theory]
    [InlineData("plain", "verifier-used-as-challenge-0123456789abcdefghijklmnop", false)]
    [InlineData(null, null, false)]
    [InlineData("S256", "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", true)]
    public async Task Authorization_requests_need_an_S256_challenge(string? method, string? challenge, bool accepted)
    {
        var clientId = await CreatePublicClientAsync();
        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid",
            ["state"] = "state-123",
            ["nonce"] = "nonce-123",
        };
        if (challenge is not null) form["code_challenge"] = challenge;
        if (method is not null) form["code_challenge_method"] = method;

        var response = await fixture.AnonymousClient.PostAsync(
            IdentityApiRoutes.OidcPushedAuthorization, new FormUrlEncodedContent(form));
        var body = await response.Content.ReadAsStringAsync();
        if (accepted)
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {body}");
        else
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {body}");
    }

    private async Task<string> CreatePublicClientAsync()
    {
        var clientId = $"pkce-{Guid.NewGuid():N}";
        await using var scope = fixture.Services.CreateAsyncScope();
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientType = OpenIddictConstants.ClientTypes.Public,
            Permissions =
            {
                OpenIddictConstants.Permissions.Endpoints.Authorization,
                OpenIddictConstants.Permissions.Endpoints.Token,
                OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
                OpenIddictConstants.Permissions.ResponseTypes.Code,
                OpenIddictConstants.Permissions.Prefixes.Scope + "openid",
            },
        };
        descriptor.RedirectUris.Add(new Uri(RedirectUri));
        await applications.CreateAsync(descriptor);
        return clientId;
    }
}
