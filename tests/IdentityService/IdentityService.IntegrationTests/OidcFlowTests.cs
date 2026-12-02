using System.Net;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

 [Collection("IdentityServiceIntegration")]
public class OidcFlowTests
{
    private readonly HttpClient _client;

    public OidcFlowTests(IdentityServiceTestFixture fixture)
    {
        _client = fixture.AnonymousClient;
    }

    [Fact]
    public async Task DiscoveryEndpoint_ReturnsValidOidcConfiguration()
    {
        var response = await _client.GetAsync("/.well-known/openid-configuration");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.EndsWith(IdentityApiRoutes.OidcRevoke, root.GetProperty("revocation_endpoint").GetString());
        var supportedClaims = root.GetProperty("claims_supported").EnumerateArray()
            .Select(claim => claim.GetString())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("email", supportedClaims);
        Assert.Contains("email_verified", supportedClaims);
        Assert.Contains("amr", supportedClaims);
        Assert.Contains("auth_time", supportedClaims);
    }

    [Fact]
    public async Task DiscoveryEndpoints_UseConfiguredIssuerInsteadOfRequestHost()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/.well-known/openid-configuration");
        request.Headers.Host = "identity-ui-alias.example.test";

        var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var issuer = new Uri(root.GetProperty("issuer").GetString()!, UriKind.Absolute);

        foreach (var endpointName in new[]
                 {
                     "authorization_endpoint",
                     "token_endpoint",
                     "jwks_uri",
                     "revocation_endpoint"
                 })
        {
            var endpoint = new Uri(root.GetProperty(endpointName).GetString()!, UriKind.Absolute);
            Assert.Equal(issuer.Scheme, endpoint.Scheme);
            Assert.Equal(issuer.Authority, endpoint.Authority);
        }
    }

    [Fact]
    public async Task JwksEndpoint_ReturnsPublicRs256SigningKeys()
    {
        var response = await _client.GetAsync("/.well-known/jwks");

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var keys = document.RootElement.GetProperty("keys").EnumerateArray().ToArray();

        Assert.NotEmpty(keys);
        // The RS256 key stays published; the optional ES256 (P-256) key may sit next to it.
        Assert.Contains(keys, key => key.GetProperty("kty").GetString() == "RSA" && key.GetProperty("alg").GetString() == "RS256");
        foreach (var key in keys)
        {
            Assert.Equal("sig", key.GetProperty("use").GetString());
            Assert.False(string.IsNullOrWhiteSpace(key.GetProperty("kid").GetString()));
            if (key.GetProperty("kty").GetString() == "EC")
            {
                Assert.Equal("ES256", key.GetProperty("alg").GetString());
                Assert.Equal("P-256", key.GetProperty("crv").GetString());
                Assert.True(key.TryGetProperty("x", out _) && key.TryGetProperty("y", out _), "EC public point must be published.");
                Assert.False(key.TryGetProperty("d", out _), "JWKS must not expose the EC private key.");
                continue;
            }

            Assert.Equal("RSA", key.GetProperty("kty").GetString());
            Assert.Equal("RS256", key.GetProperty("alg").GetString());
            Assert.True(key.TryGetProperty("n", out _), "RSA modulus must be published.");
            Assert.True(key.TryGetProperty("e", out _), "RSA exponent must be published.");

            Assert.False(key.TryGetProperty("d", out _), "JWKS must not expose the private exponent.");
            Assert.False(key.TryGetProperty("p", out _), "JWKS must not expose the first prime factor.");
            Assert.False(key.TryGetProperty("q", out _), "JWKS must not expose the second prime factor.");
            Assert.False(key.TryGetProperty("dp", out _), "JWKS must not expose private CRT parameters.");
            Assert.False(key.TryGetProperty("dq", out _), "JWKS must not expose private CRT parameters.");
            Assert.False(key.TryGetProperty("qi", out _), "JWKS must not expose private CRT parameters.");
            Assert.False(key.TryGetProperty("k", out _), "JWKS must not expose symmetric signing material.");
        }
    }

    [Fact]
    public async Task AuthorizeEndpoint_RequiresClientId()
    {
        var response = await _client.GetAsync(
            $"{IdentityApiRoutes.OidcAuthorize}?redirect_uri=https://localhost/callback&response_type=code&scope=openid");
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TokenEndpoint_RejectsInvalidCode()
    {
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = "invalid",
            ["client_id"] = "his-hope-spa",
            ["redirect_uri"] = "https://localhost/callback",
            ["code_verifier"] = "test"
        });

        var response = await _client.PostAsync(IdentityApiRoutes.OidcToken, content);
        // OpenIddict may return 401 when the invalid authorization-code
        // request is rejected before grant validation (for example when the
        // public client metadata is not available in the test store). Both
        // responses are safe rejection outcomes; neither must issue a token.
        Assert.True(
            response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized,
            await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsOk()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
