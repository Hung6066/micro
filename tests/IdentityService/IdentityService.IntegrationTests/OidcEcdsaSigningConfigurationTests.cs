using System.Security.Claims;
using System.Security.Cryptography;
using His.Hope.IdentityService.Api.Configuration;
using His.Hope.IdentityService.Api.Handlers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

public sealed class OidcEcdsaSigningConfigurationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "hishop-es256-tests", Guid.NewGuid().ToString("N"));

    public OidcEcdsaSigningConfigurationTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Default_keeps_rsa_first_and_publishes_the_ecdsa_key_after_it()
    {
        var options = Resolve(new()
        {
            ["OpenIddict:Signing:PrivateKeyPath"] = WriteRsa(),
            ["OpenIddict:Signing:KeyId"] = "rsa-active",
            ["OpenIddict:Signing:Ecdsa:PrivateKeyPath"] = WriteEcdsa(ECCurve.NamedCurves.nistP256)
        });

        Assert.Equal(SecurityAlgorithms.RsaSha256, options.PreferredSigningAlgorithm);
        var keys = options.OrderedSigningKeys();
        Assert.Equal(new[] { "rsa-active", OidcSecurityConfiguration.DefaultEcdsaKeyId }, keys.Select(key => key.KeyId));
        Assert.IsType<RsaSecurityKey>(keys[0]);
        Assert.IsType<ECDsaSecurityKey>(keys[1]);
    }

    [Fact]
    public void Es256_preference_puts_the_ecdsa_key_first()
    {
        var options = Resolve(new()
        {
            ["OpenIddict:Signing:PrivateKeyPath"] = WriteRsa(),
            ["OpenIddict:Signing:Ecdsa:PrivateKeyPath"] = WriteEcdsa(ECCurve.NamedCurves.nistP256),
            ["OpenIddict:Signing:Ecdsa:AdditionalKeys:0:PrivateKeyPath"] = WriteEcdsa(ECCurve.NamedCurves.nistP256),
            ["OpenIddict:Signing:Ecdsa:AdditionalKeys:0:KeyId"] = "es256-next",
            ["Oidc:Signing:PreferredAlgorithm"] = "es256"
        });

        var keys = options.OrderedSigningKeys();
        Assert.Equal(SecurityAlgorithms.EcdsaSha256, options.PreferredSigningAlgorithm);
        Assert.Equal(new[] { OidcSecurityConfiguration.DefaultEcdsaKeyId, "es256-next", "jwt-signing" }, keys.Select(key => key.KeyId));
    }

    [Fact]
    public void Es256_preference_without_an_ecdsa_key_fails_fast()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(new()
        {
            ["OpenIddict:Signing:PrivateKeyPath"] = WriteRsa(),
            ["Oidc:Signing:PreferredAlgorithm"] = "ES256"
        }));
        Assert.Contains("requires OpenIddict:Signing:Ecdsa:PrivateKeyPath", error.Message);
    }

    [Theory]
    [InlineData("PS256")]
    [InlineData("HS256")]
    public void Unknown_preferred_algorithm_is_rejected(string value)
    {
        Assert.Throws<InvalidOperationException>(() => Resolve(new()
        {
            ["OpenIddict:Signing:PrivateKeyPath"] = WriteRsa(),
            ["Oidc:Signing:PreferredAlgorithm"] = value
        }));
    }

    [Fact]
    public void Non_p256_ecdsa_key_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(new()
        {
            ["OpenIddict:Signing:PrivateKeyPath"] = WriteRsa(),
            ["OpenIddict:Signing:Ecdsa:PrivateKeyPath"] = WriteEcdsa(ECCurve.NamedCurves.nistP384)
        }));
        Assert.Contains("P-256", error.Message);
    }

    [Fact]
    public void Ecdsa_kid_colliding_with_the_rsa_kid_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() => Resolve(new()
        {
            ["OpenIddict:Signing:PrivateKeyPath"] = WriteRsa(),
            ["OpenIddict:Signing:KeyId"] = "same",
            ["OpenIddict:Signing:Ecdsa:PrivateKeyPath"] = WriteEcdsa(ECCurve.NamedCurves.nistP256),
            ["OpenIddict:Signing:Ecdsa:KeyId"] = "same"
        }));
    }

    [Fact]
    public void Client_override_resolves_only_listed_clients_and_known_algorithms()
    {
        var configuration = Build(new()
        {
            ["Oidc:Signing:ClientAlgorithms:0:ClientId"] = "grafana",
            ["Oidc:Signing:ClientAlgorithms:0:Algorithm"] = "ES256",
            ["Oidc:Signing:ClientAlgorithms:1:ClientId"] = "kubectl",
            ["Oidc:Signing:ClientAlgorithms:1:Algorithm"] = "rs256",
            ["Oidc:Signing:ClientAlgorithms:2:ClientId"] = "typo",
            ["Oidc:Signing:ClientAlgorithms:2:Algorithm"] = "ES512"
        });

        Assert.Equal(SecurityAlgorithms.EcdsaSha256, OidcSigningAlgorithmPolicy.ResolveClientOverride(configuration, "grafana"));
        Assert.Equal(SecurityAlgorithms.RsaSha256, OidcSigningAlgorithmPolicy.ResolveClientOverride(configuration, "kubectl"));
        Assert.Null(OidcSigningAlgorithmPolicy.ResolveClientOverride(configuration, "typo"));
        Assert.Null(OidcSigningAlgorithmPolicy.ResolveClientOverride(configuration, "GRAFANA"));
        Assert.Null(OidcSigningAlgorithmPolicy.ResolveClientOverride(configuration, "vault"));
        Assert.Null(OidcSigningAlgorithmPolicy.ResolveClientOverride(configuration, null));
    }

    [Fact]
    public void Find_credentials_returns_the_active_key_of_the_algorithm()
    {
        using var rsa = RSA.Create(2048);
        using var first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credentials = new[]
        {
            new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "rsa" }, SecurityAlgorithms.RsaSha256),
            new SigningCredentials(new ECDsaSecurityKey(first) { KeyId = "ec-active" }, SecurityAlgorithms.EcdsaSha256),
            new SigningCredentials(new ECDsaSecurityKey(second) { KeyId = "ec-next" }, SecurityAlgorithms.EcdsaSha256)
        };

        Assert.Equal("ec-active", OidcSigningAlgorithmPolicy.FindCredentials(credentials, SecurityAlgorithms.EcdsaSha256)!.Key.KeyId);
        Assert.Equal("rsa", OidcSigningAlgorithmPolicy.FindCredentials(credentials, SecurityAlgorithms.RsaSha256)!.Key.KeyId);
        Assert.Null(OidcSigningAlgorithmPolicy.FindCredentials(credentials[..1], SecurityAlgorithms.EcdsaSha256));
    }

    [Fact]
    public void Audience_policy_only_narrows()
    {
        var configuration = Build(new()
        {
            ["Oidc:AccessTokenAudiences:grafana:0"] = "his-hope-services",
            ["Oidc:AccessTokenAudiences:grafana:1"] = " his-hope-services ",
            ["Oidc:AccessTokenAudiences:grafana:2"] = "never-granted"
        });

        var allowed = AccessTokenAudiencePolicy.ResolveAllowedAudiences(configuration, "grafana");
        Assert.Equal(new[] { "his-hope-services", "never-granted" }, allowed);
        Assert.Null(AccessTokenAudiencePolicy.ResolveAllowedAudiences(configuration, "vault"));
        Assert.Null(AccessTokenAudiencePolicy.ResolveAllowedAudiences(configuration, "bad:client"));

        Assert.Equal(new[] { "his-hope-services" },
            AccessTokenAudiencePolicy.Restrict(["His.Hope", "his-hope-services"], allowed!));
        Assert.Empty(AccessTokenAudiencePolicy.Restrict(["His.Hope"], allowed!));
    }

    private OidcSecurityOptions Resolve(Dictionary<string, string?> values)
    {
        values.TryAdd("OpenIddict:AllowInsecureHttp", "false");
        return OidcSecurityConfiguration.Resolve(Build(values), new Environment("Development"));
    }

    private static IConfiguration Build(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private string WriteRsa()
    {
        using var rsa = RSA.Create(2048);
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.pem");
        File.WriteAllText(path, rsa.ExportRSAPrivateKeyPem());
        return path;
    }

    private string WriteEcdsa(ECCurve curve)
    {
        using var ecdsa = ECDsa.Create(curve);
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.pem");
        File.WriteAllText(path, ecdsa.ExportECPrivateKeyPem());
        return path;
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "IdentityService.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
