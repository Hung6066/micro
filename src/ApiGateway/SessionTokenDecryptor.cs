using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace His.Hope.ApiGateway;

/// <summary>
/// Turns the BFF session token into a bearer the downstream services can validate.
/// <para>
/// IdentityService signs the session token and then encrypts it (JWE, RSA-OAEP + A256CBC-HS512)
/// with its token encryption key. Downstream services only hold the public signing key, so an
/// encrypted bearer fails there with IDX10609 ("Decryption failed. No Keys tried"). The gateway is
/// the one place, besides IdentityService, that holds the decryption key: it unwraps the JWE and
/// forwards the inner signed JWT, which every service validates (signature, issuer, audience,
/// lifetime) as before. The token never leaves the cluster unencrypted; inside it travels over the
/// service mesh's mTLS.
/// </para>
/// <para>
/// Without <see cref="KeyPathConfigurationKey"/> (local compose, where every service shares the key
/// volume) the token is forwarded unchanged.
/// </para>
/// </summary>
public sealed class SessionTokenDecryptor
{
    /// <summary>Path of IdentityService's token encryption private key (PEM).</summary>
    public const string KeyPathConfigurationKey = "Gateway:SessionTokenDecryptionKeyPath";

    private readonly JsonWebTokenHandler _handler = new();
    private readonly TokenValidationParameters? _parameters;

    public SessionTokenDecryptor(SecurityKey? decryptionKey)
    {
        if (decryptionKey is null)
            return;

        // Identity does not stamp a kid on the session token; offer the key whatever kid is asked.
        _parameters = new TokenValidationParameters
        {
            TokenDecryptionKey = decryptionKey,
            TokenDecryptionKeys = [decryptionKey],
            TokenDecryptionKeyResolver = (_, _, _, _) => [decryptionKey],
        };
    }

    /// <summary>True when the gateway holds the decryption key.</summary>
    public bool Enabled => _parameters is not null;

    public static SessionTokenDecryptor FromConfiguration(IConfiguration configuration)
    {
        var path = configuration[KeyPathConfigurationKey];
        if (string.IsNullOrWhiteSpace(path))
            return new SessionTokenDecryptor(null);

        var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(path));
        return new SessionTokenDecryptor(new RsaSecurityKey(rsa));
    }

    /// <summary>
    /// The bearer to forward: the inner signed JWT of an encrypted session token, or the token
    /// itself when it is not encrypted or no key is configured.
    /// </summary>
    /// <exception cref="SecurityTokenException">The token is encrypted but cannot be decrypted.</exception>
    /// <exception cref="ArgumentException">The token is not a JWT.</exception>
    public string ToForwardedBearer(string sessionToken)
    {
        if (_parameters is null)
            return sessionToken;

        var token = new JsonWebToken(sessionToken);
        return token.IsEncrypted ? _handler.DecryptToken(token, _parameters) : sessionToken;
    }
}
