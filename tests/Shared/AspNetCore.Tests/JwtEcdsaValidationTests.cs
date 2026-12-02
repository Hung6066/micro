using System.Security.Claims;
using System.Security.Cryptography;
using FluentAssertions;
using His.Hope.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace His.Hope.AspNetCore.Tests;

/// <summary>
/// IdentityService can sign with ES256 next to RS256. The shared validator must accept both
/// (as nested JWE like OpenIddict access tokens) and must still reject keys it does not trust.
/// </summary>
public sealed class JwtEcdsaValidationTests : IDisposable
{
    private const string Issuer = "https://identity.test/";
    private const string Audience = "his-hope-services";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "hishop-jwt-es256", Guid.NewGuid().ToString("N"));
    private readonly RSA _signingRsa = RSA.Create(2048);
    private readonly RSA _encryptionRsa = RSA.Create(2048);
    private readonly ECDsa _signingEcdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public JwtEcdsaValidationTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        _signingRsa.Dispose();
        _encryptionRsa.Dispose();
        _signingEcdsa.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Es256_and_rs256_nested_tokens_both_validate()
    {
        var parameters = BuildParameters(includeEcdsaKey: true);

        parameters.ValidAlgorithms.Should().Contain(new[] { SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256 });
        (await ValidateAsync(CreateToken(new ECDsaSecurityKey(_signingEcdsa) { KeyId = "oidc-signing-es256" }, SecurityAlgorithms.EcdsaSha256), parameters))
            .IsValid.Should().BeTrue();
        (await ValidateAsync(CreateToken(new RsaSecurityKey(_signingRsa) { KeyId = "jwt-signing" }, SecurityAlgorithms.RsaSha256), parameters))
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Es256_token_from_an_untrusted_key_is_rejected()
    {
        var parameters = BuildParameters(includeEcdsaKey: true);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var result = await ValidateAsync(CreateToken(new ECDsaSecurityKey(other) { KeyId = "oidc-signing-es256" }, SecurityAlgorithms.EcdsaSha256), parameters);

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Without_the_ecdsa_key_configured_nothing_changes_for_rs256()
    {
        var parameters = BuildParameters(includeEcdsaKey: false);

        parameters.IssuerSigningKeys.Should().BeNullOrEmpty();
        (await ValidateAsync(CreateToken(new RsaSecurityKey(_signingRsa), SecurityAlgorithms.RsaSha256), parameters))
            .IsValid.Should().BeTrue();
        (await ValidateAsync(CreateToken(new ECDsaSecurityKey(_signingEcdsa), SecurityAlgorithms.EcdsaSha256), parameters))
            .IsValid.Should().BeFalse();
    }

    private TokenValidationParameters BuildParameters(bool includeEcdsaKey)
    {
        var rsaPublic = Path.Combine(_directory, "rsa-public.pem");
        File.WriteAllText(rsaPublic, _signingRsa.ExportSubjectPublicKeyInfoPem());
        var values = new Dictionary<string, string?>
        {
            ["Jwt:Authority"] = "https://identity.test",
            ["Jwt:Issuer"] = Issuer,
            ["Jwt:Audience"] = Audience,
            ["Jwt:RsaPublicKeyPath"] = rsaPublic,
            ["Jwt:RsaEncryptionPrivateKey"] = _encryptionRsa.ExportRSAPrivateKeyPem()
        };
        if (includeEcdsaKey)
        {
            var ecPublic = Path.Combine(_directory, "ec-public.pem");
            File.WriteAllText(ecPublic, _signingEcdsa.ExportSubjectPublicKeyInfoPem());
            values["Jwt:EcdsaPublicKeyPath"] = ecPublic;
        }

        var services = new ServiceCollection();
        services.AddHisHopeJwtAuthentication(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters.Clone();
    }

    private string CreateToken(SecurityKey signingKey, string algorithm) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Subject = new ClaimsIdentity([new Claim("sub", "user-1")]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(signingKey, algorithm),
            EncryptingCredentials = new EncryptingCredentials(
                new RsaSecurityKey(_encryptionRsa.ExportParameters(false)) { KeyId = "oidc-encryption-v1" },
                SecurityAlgorithms.RsaOAEP,
                SecurityAlgorithms.Aes256CbcHmacSha512)
        });

    private static Task<TokenValidationResult> ValidateAsync(string token, TokenValidationParameters parameters) =>
        new JsonWebTokenHandler().ValidateTokenAsync(token, parameters);
}
