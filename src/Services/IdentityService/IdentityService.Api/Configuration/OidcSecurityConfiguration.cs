using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace His.Hope.IdentityService.Api.Configuration;

public sealed record OidcSecurityOptions(
    SecurityKey? SigningKey,
    SecurityKey? EncryptionKey,
    IReadOnlyList<SecurityKey> EncryptionKeys,
    bool UseEphemeralDevelopmentKeys,
    bool AllowInsecureHttp)
{
    /// <summary>
    /// Extra signing keys published in the JWKS and accepted for validation: the
    /// previous key while its tokens are still valid, or the next key before it
    /// becomes active. Rotation = add the new key here, deploy, then swap it with
    /// <see cref="SigningKey"/> and keep the old one here until its tokens expire.
    /// </summary>
    public IReadOnlyList<SecurityKey> AdditionalSigningKeys { get; init; } = [];

    /// <summary>
    /// Optional ECDSA P-256 (ES256) signing key from <c>OpenIddict:Signing:Ecdsa:PrivateKeyPath</c>.
    /// It is always published in the JWKS when configured; it signs tokens only when
    /// <c>Oidc:Signing:PreferredAlgorithm</c> is ES256 or a client override asks for ES256.
    /// </summary>
    public SecurityKey? EcdsaSigningKey { get; init; }

    /// <summary>Extra ES256 keys published and accepted for validation (rotation overlap).</summary>
    public IReadOnlyList<SecurityKey> AdditionalEcdsaSigningKeys { get; init; } = [];

    /// <summary>
    /// <c>Oidc:Signing:PreferredAlgorithm</c>: RS256 (default, unchanged behaviour) or ES256.
    /// </summary>
    public string PreferredSigningAlgorithm { get; init; } = SecurityAlgorithms.RsaSha256;

    /// <summary>
    /// Signing keys in OpenIddict registration order. OpenIddict signs with the first
    /// registered key (its sort keeps the registration order for keys of this kind), so
    /// the preferred algorithm's active key goes first and every other key is published
    /// and accepted for validation only.
    /// </summary>
    public IReadOnlyList<SecurityKey> OrderedSigningKeys()
    {
        var rsa = new List<SecurityKey>();
        if (SigningKey is not null)
            rsa.Add(SigningKey);
        rsa.AddRange(AdditionalSigningKeys);
        var ecdsa = new List<SecurityKey>();
        if (EcdsaSigningKey is not null)
            ecdsa.Add(EcdsaSigningKey);
        ecdsa.AddRange(AdditionalEcdsaSigningKeys);

        return string.Equals(PreferredSigningAlgorithm, SecurityAlgorithms.EcdsaSha256, StringComparison.Ordinal)
            ? [.. ecdsa, .. rsa]
            : [.. rsa, .. ecdsa];
    }
}

public static class OidcSecurityConfiguration
{
    public static OidcSecurityOptions Resolve(IConfiguration configuration, IHostEnvironment environment)
    {
        var signingKey = TryLoadRsaSigningKey(configuration);
        var encryptionKeys = LoadRsaEncryptionKeys(configuration);
        var encryptionKey = encryptionKeys.FirstOrDefault();
        var allowInsecureHttp = configuration.GetValue<bool?>("OpenIddict:AllowInsecureHttp")
            ?? environment.IsDevelopment();
        var localHttpMode = configuration.GetValue("HisHope:LocalHttpMode", false);

        if (environment.IsProduction() && (signingKey is null || encryptionKey is null))
        {
            if (signingKey is null)
            {
                throw new InvalidOperationException(
                    "OpenIddict production signing requires a persistent RSA key. " +
                    "Set OpenIddict:Signing:PrivateKeyPath or Jwt:RsaPrivateKeyPath.");
            }

            throw new InvalidOperationException(
                "OpenIddict production encryption requires a persistent RSA key. " +
                "Set OpenIddict:Encryption:PrivateKeyPath or Jwt:RsaEncryptionPrivateKeyPath.");
        }

        if (environment.IsProduction() && allowInsecureHttp && !localHttpMode)
        {
            throw new InvalidOperationException(
                "OpenIddict:AllowInsecureHttp cannot be true in Production.");
        }

        var preferredAlgorithm = ResolvePreferredSigningAlgorithm(configuration);
        var additionalSigningKeys = LoadAdditionalSigningKeys(configuration, signingKey?.KeyId);
        var ecdsaSigningKey = TryLoadEcdsaSigningKey(configuration);
        var rsaKeyIds = additionalSigningKeys.Select(key => key.KeyId).Append(signingKey?.KeyId).ToArray();
        if (ecdsaSigningKey is not null && rsaKeyIds.Contains(ecdsaSigningKey.KeyId, StringComparer.Ordinal))
            throw new InvalidOperationException(
                "OpenIddict:Signing:Ecdsa:KeyId must differ from every RSA signing key id.");
        var additionalEcdsaKeys = LoadAdditionalEcdsaSigningKeys(
            configuration, rsaKeyIds.Append(ecdsaSigningKey?.KeyId).ToArray());
        if (preferredAlgorithm == SecurityAlgorithms.EcdsaSha256 && ecdsaSigningKey is null)
            throw new InvalidOperationException(
                $"{PreferredSigningAlgorithmKey}=ES256 requires OpenIddict:Signing:Ecdsa:PrivateKeyPath.");

        return new OidcSecurityOptions(
            signingKey,
            encryptionKey,
            encryptionKeys,
            UseEphemeralDevelopmentKeys: signingKey is null && encryptionKey is null,
            AllowInsecureHttp: allowInsecureHttp)
        {
            AdditionalSigningKeys = additionalSigningKeys,
            EcdsaSigningKey = ecdsaSigningKey,
            AdditionalEcdsaSigningKeys = additionalEcdsaKeys,
            PreferredSigningAlgorithm = preferredAlgorithm
        };
    }

    /// <summary>Configuration key of the preferred OIDC signing algorithm (RS256 default, or ES256).</summary>
    public const string PreferredSigningAlgorithmKey = "Oidc:Signing:PreferredAlgorithm";

    /// <summary>Default kid of the ES256 signing key.</summary>
    public const string DefaultEcdsaKeyId = "oidc-signing-es256";

    /// <summary>
    /// Normalizes <c>Oidc:Signing:PreferredAlgorithm</c>. Unset means RS256; any value
    /// other than RS256/ES256 is a configuration error rather than a silent fallback.
    /// </summary>
    public static string ResolvePreferredSigningAlgorithm(IConfiguration configuration)
        => NormalizeSigningAlgorithm(configuration[PreferredSigningAlgorithmKey])
            ?? throw new InvalidOperationException(
                $"{PreferredSigningAlgorithmKey} must be RS256 or ES256.");

    /// <summary>Returns RS256/ES256 for a configured value, RS256 for an empty one and null for anything else.</summary>
    public static string? NormalizeSigningAlgorithm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return SecurityAlgorithms.RsaSha256;
        return value.Trim().ToUpperInvariant() switch
        {
            "RS256" => SecurityAlgorithms.RsaSha256,
            "ES256" => SecurityAlgorithms.EcdsaSha256,
            _ => null
        };
    }

    private static SecurityKey? TryLoadEcdsaSigningKey(IConfiguration configuration)
    {
        var path = FirstNonPlaceholder(configuration["OpenIddict:Signing:Ecdsa:PrivateKeyPath"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        return CreateEcdsaKey(path, FirstNonPlaceholder(configuration["OpenIddict:Signing:Ecdsa:KeyId"]) ?? DefaultEcdsaKeyId);
    }

    private static IReadOnlyList<SecurityKey> LoadAdditionalEcdsaSigningKeys(IConfiguration configuration, IReadOnlyCollection<string?> usedKeyIds)
    {
        var keys = new List<SecurityKey>();
        foreach (var section in configuration.GetSection("OpenIddict:Signing:Ecdsa:AdditionalKeys").GetChildren())
        {
            var path = FirstNonPlaceholder(section["PrivateKeyPath"]);
            var keyId = FirstNonPlaceholder(section["KeyId"]);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;
            if (string.IsNullOrWhiteSpace(keyId) ||
                usedKeyIds.Contains(keyId, StringComparer.Ordinal) ||
                keys.Any(existing => string.Equals(existing.KeyId, keyId, StringComparison.Ordinal)))
                throw new InvalidOperationException(
                    "Each OpenIddict:Signing:Ecdsa:AdditionalKeys entry needs a KeyId that differs from every other signing key.");

            keys.Add(CreateEcdsaKey(path, keyId));
        }
        return keys;
    }

    private static ECDsaSecurityKey CreateEcdsaKey(string path, string keyId)
    {
        var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(File.ReadAllText(path));
        // ES256 is P-256 only. A P-384/P-521 key would make OpenIddict pick ES384/ES512,
        // which the relying parties are not configured to accept.
        if (ecdsa.KeySize != 256)
        {
            ecdsa.Dispose();
            throw new InvalidOperationException("The OpenIddict ES256 signing key must be an ECDSA P-256 key.");
        }
        return new ECDsaSecurityKey(ecdsa) { KeyId = keyId };
    }

    private static IReadOnlyList<SecurityKey> LoadAdditionalSigningKeys(IConfiguration configuration, string? activeKeyId)
    {
        var keys = new List<SecurityKey>();
        foreach (var section in configuration.GetSection("OpenIddict:Signing:AdditionalKeys").GetChildren())
        {
            var path = FirstNonPlaceholder(section["PrivateKeyPath"]);
            var keyId = FirstNonPlaceholder(section["KeyId"]);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;
            // Every published key needs its own kid, otherwise relying parties
            // cannot tell which key signed a token during the overlap.
            if (string.IsNullOrWhiteSpace(keyId) ||
                string.Equals(keyId, activeKeyId, StringComparison.Ordinal) ||
                keys.Any(existing => string.Equals(existing.KeyId, keyId, StringComparison.Ordinal)))
                throw new InvalidOperationException(
                    "Each OpenIddict:Signing:AdditionalKeys entry needs a KeyId that differs from every other signing key.");

            var rsa = RSA.Create();
            rsa.ImportFromPem(File.ReadAllText(path));
            keys.Add(new RsaSecurityKey(rsa) { KeyId = keyId });
        }
        return keys;
    }

    private static SecurityKey? TryLoadRsaSigningKey(IConfiguration configuration)
    {
        var privateKeyPath = FirstNonPlaceholder(
            configuration["OpenIddict:Signing:PrivateKeyPath"],
            configuration["Jwt:RsaPrivateKeyPath"]);

        if (string.IsNullOrWhiteSpace(privateKeyPath) || !File.Exists(privateKeyPath))
            return null;

        var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(privateKeyPath));

        return new RsaSecurityKey(rsa)
        {
            KeyId = configuration["OpenIddict:Signing:KeyId"]
                ?? configuration["Vault:Transit:KeyName"]
                ?? "jwt-signing"
        };
    }

    private static IReadOnlyList<SecurityKey> LoadRsaEncryptionKeys(IConfiguration configuration)
    {
        var configuredPaths = new List<string?>
        {
            configuration["OpenIddict:Encryption:PrivateKeyPath"],
            configuration["Jwt:RsaEncryptionPrivateKeyPath"],
            configuration["OpenIddict:Encryption:PreviousPrivateKeyPath"]
        };
        configuredPaths.AddRange(configuration.GetSection("OpenIddict:Encryption:PrivateKeyPaths").GetChildren().Select(section => section.Value));

        var keys = new List<SecurityKey>();
        foreach (var privateKeyPath in configuredPaths.Select(path => FirstNonPlaceholder(path)).Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(privateKeyPath))
                continue;

            var rsa = RSA.Create();
            rsa.ImportFromPem(File.ReadAllText(privateKeyPath));

            // The first key keeps the configured id; older keys kept for decryption
            // get a suffix so no two keys share a kid.
            var encryptionKeyId = configuration["OpenIddict:Encryption:KeyId"] ?? "oidc-encryption";
            keys.Add(new RsaSecurityKey(rsa)
            {
                KeyId = keys.Count == 0 ? encryptionKeyId : $"{encryptionKeyId}-{keys.Count + 1}"
            });
        }

        return keys;
    }

    private static string? FirstNonPlaceholder(params string?[] values)
    {
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            if (value.StartsWith("${", StringComparison.Ordinal) && value.EndsWith('}'))
                continue;

            return value;
        }

        return null;
    }
}
