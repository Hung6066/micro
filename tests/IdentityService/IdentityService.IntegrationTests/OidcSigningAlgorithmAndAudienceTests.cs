using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// ES256 signing key next to RSA (published, RS256 preferred, per-client override) and the
/// per-client access-token audience restriction. Overrides are set per test client id at
/// run time, so the rest of the suite keeps the defaults.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class OidcSigningAlgorithmAndAudienceTests
{
    private readonly IdentityServiceTestFixture _fixture;

    public OidcSigningAlgorithmAndAudienceTests(IdentityServiceTestFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Jwks_publishes_the_rsa_and_the_p256_signing_keys_with_distinct_kids()
    {
        var response = await _fixture.AnonymousClient.GetAsync("/.well-known/jwks");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);

        var keys = JsonDocument.Parse(body).RootElement.GetProperty("keys").EnumerateArray().ToArray();
        var rsa = Assert.Single(keys, key => key.GetProperty("kty").GetString() == "RSA" && key.GetProperty("use").GetString() == "sig");
        var ec = Assert.Single(keys, key => key.GetProperty("kty").GetString() == "EC");
        Assert.Equal("P-256", ec.GetProperty("crv").GetString());
        Assert.Equal("ES256", ec.GetProperty("alg").GetString());
        Assert.Equal("oidc-signing-es256", ec.GetProperty("kid").GetString());
        Assert.NotEqual(rsa.GetProperty("kid").GetString(), ec.GetProperty("kid").GetString());
        // Only public material is published.
        Assert.False(ec.TryGetProperty("d", out _));
    }

    [Fact]
    public async Task Client_without_override_still_gets_rs256_tokens()
    {
        var client = await CreateWorkloadClientAsync();

        var token = await RequestTokenAsync(client);

        var inner = DecryptInnerToken(token);
        Assert.Equal(SecurityAlgorithms.RsaSha256, inner.Alg);
        Assert.Equal(HttpStatusCode.Forbidden, await GetStatusWithTokenAsync(token));
    }

    [Fact]
    public async Task Client_listed_for_es256_gets_es256_tokens_accepted_by_the_shared_validator()
    {
        var client = await CreateWorkloadClientAsync();
        var configuration = _fixture.Services.GetRequiredService<IConfiguration>();
        var index = Guid.NewGuid().ToString("N");
        configuration[$"Oidc:Signing:ClientAlgorithms:{index}:ClientId"] = client.ClientId;
        configuration[$"Oidc:Signing:ClientAlgorithms:{index}:Algorithm"] = "ES256";
        try
        {
            var token = await RequestTokenAsync(client);

            var inner = DecryptInnerToken(token);
            Assert.Equal(SecurityAlgorithms.EcdsaSha256, inner.Alg);
            Assert.Equal("oidc-signing-es256", inner.Kid);
            // 403 from the endpoint's ownership check, not 401: His.Hope.AspNetCore accepted the ES256 token.
            Assert.Equal(HttpStatusCode.Forbidden, await GetStatusWithTokenAsync(token));
        }
        finally
        {
            configuration[$"Oidc:Signing:ClientAlgorithms:{index}:ClientId"] = null;
        }
    }

    [Fact]
    public async Task Audience_restriction_narrows_aud_and_refuses_disjoint_lists()
    {
        var client = await CreateWorkloadClientAsync();
        var configuration = _fixture.Services.GetRequiredService<IConfiguration>();

        var unrestricted = DecryptInnerToken(await RequestTokenAsync(client));
        var defaultAudiences = unrestricted.Audiences.ToArray();
        Assert.Contains(client.Audience, defaultAudiences);

        configuration[$"Oidc:AccessTokenAudiences:{client.ClientId}:0"] = client.Audience;
        configuration[$"Oidc:AccessTokenAudiences:{client.ClientId}:1"] = "not-granted-by-any-scope";
        try
        {
            var restricted = DecryptInnerToken(await RequestTokenAsync(client));
            Assert.Equal(new[] { client.Audience }, restricted.Audiences.ToArray());

            configuration[$"Oidc:AccessTokenAudiences:{client.ClientId}:0"] = "another-resource";
            var refused = await PostTokenRequestAsync(client);
            var body = await refused.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            // The service renders OAuth errors as problem details (errorCode = the OAuth error).
            Assert.Equal("invalid_target", JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString());
        }
        finally
        {
            configuration[$"Oidc:AccessTokenAudiences:{client.ClientId}:0"] = null;
            configuration[$"Oidc:AccessTokenAudiences:{client.ClientId}:1"] = null;
        }

        // Removing the entry restores the original audiences.
        Assert.Equal(defaultAudiences, DecryptInnerToken(await RequestTokenAsync(client)).Audiences.ToArray());
    }

    private sealed record WorkloadClient(string ClientId, string ClientSecret, string Audience);

    private async Task<WorkloadClient> CreateWorkloadClientAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var clientId = $"openship-provisioner-{suffix}";
        var clientSecret = $"secret-{Guid.NewGuid():N}{Guid.NewGuid():N}";

        await using var seed = _fixture.Services.CreateAsyncScope();
        var audience = seed.ServiceProvider.GetRequiredService<IConfiguration>()["Jwt:Audience"]!;
        var db = seed.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var scope = new IamScope { Key = $"tenant-{suffix}", DisplayName = "Signing test tenant", Kind = "tenant" };
        db.IamScopes.Add(scope);
        db.IamWorkloadRoles.Add(new IamWorkloadRole
        {
            Key = clientId,
            DisplayName = "Signing test workload",
            ScopeId = scope.Id,
            Audience = audience,
            TrustPolicyJson = JsonSerializer.Serialize(new { principals = new[] { clientId } }),
            PermissionsJson = "[]",
            MaxSessionSeconds = 900
        });
        await db.SaveChangesAsync();

        var scopes = seed.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>();
        if (await scopes.FindByNameAsync(IdentityApiRoutes.OpenShipClientReconcileScope) is null)
        {
            var scopeDescriptor = new OpenIddictScopeDescriptor { Name = IdentityApiRoutes.OpenShipClientReconcileScope };
            scopeDescriptor.Resources.Add(audience);
            await scopes.CreateAsync(scopeDescriptor);
        }

        var applications = seed.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            ClientSecret = clientSecret,
            ClientType = OpenIddictConstants.ClientTypes.Confidential,
            DisplayName = "Signing test workload"
        };
        descriptor.Permissions.UnionWith(new[]
        {
            OpenIddictConstants.Permissions.Endpoints.Token,
            OpenIddictConstants.Permissions.GrantTypes.ClientCredentials,
            OpenIddictConstants.Permissions.Prefixes.Scope + IdentityApiRoutes.OpenShipClientReconcileScope
        });
        await applications.CreateAsync(descriptor);
        return new WorkloadClient(clientId, clientSecret, audience);
    }

    private Task<HttpResponseMessage> PostTokenRequestAsync(WorkloadClient client) =>
        _fixture.AnonymousClient.PostAsync(IdentityApiRoutes.OidcToken, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = OpenIddictConstants.GrantTypes.ClientCredentials,
            ["client_id"] = client.ClientId,
            ["client_secret"] = client.ClientSecret,
            ["scope"] = IdentityApiRoutes.OpenShipClientReconcileScope
        }));

    private async Task<string> RequestTokenAsync(WorkloadClient client)
    {
        using var response = await PostTokenRequestAsync(client);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("access_token").GetString()!;
    }

    private async Task<HttpStatusCode> GetStatusWithTokenAsync(string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{IdentityApiRoutes.OpenShipProvisioningClients}/os-000000000000-{new string('0', 32)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _fixture.AnonymousClient.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>OpenIddict access tokens are JWE; the signing algorithm is on the inner JWS.</summary>
    private JsonWebToken DecryptInnerToken(string token)
    {
        var configuration = _fixture.Services.GetRequiredService<IConfiguration>();
        var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(configuration["Jwt:RsaEncryptionPrivateKeyPath"]!));
        var handler = new JsonWebTokenHandler();
        var outer = handler.ReadJsonWebToken(token);
        var inner = handler.DecryptToken(outer, new TokenValidationParameters
        {
            TokenDecryptionKeys = [new RsaSecurityKey(rsa) { KeyId = outer.Kid }]
        });
        return handler.ReadJsonWebToken(inner);
    }
}
