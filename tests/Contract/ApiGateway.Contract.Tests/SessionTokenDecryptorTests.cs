using System.Security.Cryptography;
using FluentAssertions;
using His.Hope.ApiGateway;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ApiGateway.Contract.Tests;

/// <summary>
/// The BFF session token is signed and then encrypted by IdentityService. Downstream services hold
/// only the public signing key, so the gateway must forward the inner signed JWT.
/// </summary>
public sealed class SessionTokenDecryptorTests
{
    private const string Issuer = "https://identity.example/";
    private const string Audience = "manufacturing-api";

    private static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048));
    private static readonly RsaSecurityKey EncryptionKey = new(RSA.Create(2048));

    /// <summary>Same shape as IdentityService's JwtTokenGenerator.</summary>
    private static string IdentitySessionToken(SecurityKey encryptionKey) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Claims = new Dictionary<string, object> { ["sub"] = "user-1", ["portal_class"] = "operator" },
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256),
            EncryptingCredentials = new EncryptingCredentials(
                encryptionKey, SecurityAlgorithms.RsaOAEP, SecurityAlgorithms.Aes256CbcHmacSha512),
        });

    /// <summary>What manufacturing has: the public signing key and no decryption key.</summary>
    private static TokenValidationParameters DownstreamService() => new()
    {
        ValidIssuer = Issuer,
        ValidAudience = Audience,
        IssuerSigningKey = SigningKey,
    };

    [Fact]
    public async Task Forwards_the_inner_signed_jwt_that_a_service_without_the_decryption_key_accepts()
    {
        var sessionToken = IdentitySessionToken(EncryptionKey);
        var downstream = new JsonWebTokenHandler();

        (await downstream.ValidateTokenAsync(sessionToken, DownstreamService())).IsValid
            .Should().BeFalse("today's production failure: IDX10609 at the service");

        var bearer = new SessionTokenDecryptor(EncryptionKey).ToForwardedBearer(sessionToken);

        new JsonWebToken(bearer).IsEncrypted.Should().BeFalse();
        var result = await downstream.ValidateTokenAsync(bearer, DownstreamService());
        result.IsValid.Should().BeTrue(result.Exception?.Message);
        result.ClaimsIdentity.FindFirst("sub")!.Value.Should().Be("user-1");
    }

    [Fact]
    public void Leaves_a_token_unchanged_without_a_key_or_when_it_is_not_encrypted()
    {
        var encrypted = IdentitySessionToken(EncryptionKey);
        new SessionTokenDecryptor(null).ToForwardedBearer(encrypted).Should().Be(encrypted);

        var signedOnly = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Expires = DateTime.UtcNow.AddMinutes(10),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256),
        });
        new SessionTokenDecryptor(EncryptionKey).ToForwardedBearer(signedOnly).Should().Be(signedOnly);
    }

    [Fact]
    public void A_token_encrypted_for_another_key_is_refused()
    {
        var other = new RsaSecurityKey(RSA.Create(2048));
        var act = () => new SessionTokenDecryptor(EncryptionKey).ToForwardedBearer(IdentitySessionToken(other));
        act.Should().Throw<SecurityTokenException>();
    }

    [Fact]
    public void Loads_the_key_from_a_pem_file()
    {
        using var rsa = RSA.Create(2048);
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, rsa.ExportPkcs8PrivateKeyPem());
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [SessionTokenDecryptor.KeyPathConfigurationKey] = path })
                .Build();

            var decryptor = SessionTokenDecryptor.FromConfiguration(configuration);
            decryptor.Enabled.Should().BeTrue();
            var token = IdentitySessionToken(new RsaSecurityKey(rsa.ExportParameters(false)));
            new JsonWebToken(decryptor.ToForwardedBearer(token)).IsEncrypted.Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
