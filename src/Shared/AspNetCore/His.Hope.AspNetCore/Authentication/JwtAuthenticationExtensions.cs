using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using His.Hope.AspNetCore.Authentication.Revocation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace His.Hope.AspNetCore.Authentication;

public sealed class JwtAuthenticationOptions
{
    public string? Key { get; set; }
    public string? Authority { get; set; }
    public string? MetadataAddress { get; set; }
    public string? PublicKeyPath { get; set; }
    /// <summary>
    /// Optional PEM path of IdentityService's ES256 public key (<c>Jwt:EcdsaPublicKeyPath</c>), for
    /// services that validate with static keys instead of (or as well as) the JWKS.
    /// </summary>
    public string? EcdsaPublicKeyPath { get; set; }
    public string? EncryptionPrivateKey { get; set; }
    public string? EncryptionPrivateKeyPath { get; set; }
    public string? Issuer { get; set; }
    public string[] ValidIssuers { get; set; } = [];
    public string? Audience { get; set; }
    public string[] AdditionalAudiences { get; set; } = [];
    public bool RuntimeIdentityEnabled { get; set; }
    public bool AllowHttp { get; set; }
    public int BackchannelTimeoutSeconds { get; set; } = 10;
    public int ClockSkewMinutes { get; set; } = 1;
}

public static class JwtAuthenticationExtensions
{
    public static IServiceCollection AddHisHopeJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<JwtAuthenticationOptions>? configure = null)
    {
        var runtimeIssuer = Environment.GetEnvironmentVariable("OPENSHIP_OIDC_ISSUER");
        var runtimeAudience = Environment.GetEnvironmentVariable("OPENSHIP_OIDC_AUDIENCE");
        var runtimeIdentityEnabled = !string.IsNullOrWhiteSpace(runtimeIssuer) ||
            !string.IsNullOrWhiteSpace(runtimeAudience);
        if (runtimeIdentityEnabled &&
            (string.IsNullOrWhiteSpace(runtimeIssuer) || string.IsNullOrWhiteSpace(runtimeAudience)))
        {
            throw new InvalidOperationException(
                "OpenShip Runtime Identity requires both OPENSHIP_OIDC_ISSUER and OPENSHIP_OIDC_AUDIENCE.");
        }

        var options = new JwtAuthenticationOptions
        {
            Key = configuration["Jwt:Key"],
            Authority = runtimeIssuer ?? configuration["Jwt:Authority"],
            MetadataAddress = runtimeIssuer is not null
                ? $"{runtimeIssuer.TrimEnd('/')}/.well-known/openid-configuration"
                : configuration["Jwt:MetadataAddress"],
            PublicKeyPath = configuration["Jwt:RsaPublicKeyPath"],
            EcdsaPublicKeyPath = configuration["Jwt:EcdsaPublicKeyPath"],
            EncryptionPrivateKey = configuration["Jwt:RsaEncryptionPrivateKey"],
            EncryptionPrivateKeyPath = configuration["Jwt:RsaEncryptionPrivateKeyPath"],
            Issuer = runtimeIssuer ?? configuration["Jwt:Issuer"],
            ValidIssuers = runtimeIssuer is not null
                ? [runtimeIssuer]
                : configuration.GetSection("Jwt:ValidIssuers").Get<string[]>() ?? [],
            Audience = runtimeAudience ?? configuration["Jwt:Audience"],
            AdditionalAudiences = runtimeIdentityEnabled
                ? []
                : configuration.GetSection("Jwt:AdditionalAudiences").Get<string[]>() ?? [],
            RuntimeIdentityEnabled = runtimeIdentityEnabled,
            AllowHttp = configuration.GetValue("Jwt:AllowHttp", false),
            BackchannelTimeoutSeconds = configuration.GetValue("Jwt:BackchannelTimeoutSeconds", 10),
            ClockSkewMinutes = configuration.GetValue("Jwt:ClockSkewMinutes", 1)
        };
        configure?.Invoke(options);

        // Configuration templates intentionally contain ${...} markers. They
        // must never activate the legacy HMAC branch in production.
        var useOidc = options.RuntimeIdentityEnabled
            || string.IsNullOrWhiteSpace(options.Key)
            || options.Key.Contains("${", StringComparison.Ordinal)
            || !string.IsNullOrWhiteSpace(options.PublicKeyPath)
            || !string.IsNullOrWhiteSpace(options.EncryptionPrivateKeyPath);
        services.AddHttpClient("HisHopeJwtBackchannel", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(Math.Max(1, options.BackchannelTimeoutSeconds));
        });

        services.AddAuthentication(authentication =>
            {
                authentication.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                authentication.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(jwt => ConfigureBearer(jwt, options, useOidc));

        // Platform-wide revocation (blacklisted jti, "revoked before" per user and per known
        // device). Opt-in per service through Authentication:Revocation:Enabled.
        services.AddHisHopeTokenRevocationCheck(configuration);
        services.AddAuthorization();
        return services;
    }

    private static void ConfigureBearer(
        JwtBearerOptions jwt,
        JwtAuthenticationOptions settings,
        bool useOidc)
    {
        // Preserve OIDC claim names (amr, auth_time, permissions, tenant_id)
        // so assurance and tenant policies evaluate the canonical contract.
        // Subject normalization below adds the framework aliases explicitly.
        jwt.MapInboundClaims = false;
        jwt.RequireHttpsMetadata = !settings.AllowHttp;
        jwt.TokenValidationParameters = useOidc
            ? CreateOidcValidationParameters(settings)
            : CreateSymmetricValidationParameters(settings);

        if (useOidc)
        {
            var authority = settings.Authority ?? "http://identityservice:5001";
            jwt.Authority = authority;
            jwt.MetadataAddress = settings.MetadataAddress
                ?? $"{authority.TrimEnd('/')}/.well-known/openid-configuration";
        }

        jwt.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) &&
                    context.HttpContext.Request.Path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase))
                {
                    context.Token = accessToken;
                }

                return Task.CompletedTask;
            },
            OnAuthenticationFailed = context =>
            {
                var logger = context.HttpContext.RequestServices.GetService<ILoggerFactory>()
                    ?.CreateLogger("His.Hope.AspNetCore.Authentication");
                logger?.LogWarning(context.Exception, "JWT authentication failed");
                return Task.CompletedTask;
            },
            OnTokenValidated = context =>
            {
                // ASP.NET Core may map the JWT `sub` claim to
                // ClaimTypes.NameIdentifier. Keep both canonical forms on
                // the principal so every service and newly-added endpoint
                // observes the same user identity contract.
                HisHopeUserClaims.NormalizeSubjectClaims(context.Principal);

                return TokenRevocationValidator.ValidateTokenAsync(context);
            },
            OnChallenge = context =>
            {
                TokenRevocationValidator.ApplyChallenge(context);
                return Task.CompletedTask;
            }
        };
    }

    private static TokenValidationParameters CreateOidcValidationParameters(JwtAuthenticationOptions settings)
    {
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            // Validate both the configured service audience and the OpenIddict
            // resource used by service-to-service access tokens. Accepting an
            // arbitrary audience would let a token minted for another resource
            // cross the service boundary.
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = settings.ValidIssuers is { Length: > 0 }
                ? null
                : settings.Issuer ?? "His.Hope.IdentityService",
            ValidIssuers = settings.ValidIssuers is { Length: > 0 }
                ? settings.ValidIssuers
                : null,
            ValidAudiences = BuildValidAudiences(settings),
            RoleClaimType = "role",
            NameClaimType = "sub",
            // The session token is a nested JWT: RSA-SHA256 signs the inner JWS,
            // while RSA-OAEP/RSA-OAEP-256 wraps the JWE content-encryption key.
            // Include both key-wrapping variants and the content algorithm so
            // rotated OpenIddict and BFF session tokens reach the decryption keys.
            // ES256 (P-256) is accepted for the inner JWS too: IdentityService can sign
            // tokens with its ECDSA key (Oidc:Signing:PreferredAlgorithm / per-client
            // override). The key comes from the JWKS or from Jwt:EcdsaPublicKeyPath.
            ValidAlgorithms =
            [
                SecurityAlgorithms.RsaSha256,
                SecurityAlgorithms.EcdsaSha256,
                SecurityAlgorithms.RsaOAEP,
                SecurityAlgorithms.RsaOaepKeyWrap,
                SecurityAlgorithms.Aes256CbcHmacSha512
            ],
            ClockSkew = TimeSpan.FromMinutes(Math.Max(0, settings.ClockSkewMinutes))
        };

        if (!string.IsNullOrWhiteSpace(settings.PublicKeyPath) && File.Exists(settings.PublicKeyPath))
        {
            // Vault/CSI may materialize either PEM text or binary DER/SPKI
            // depending on how the key was seeded. Accept both encodings so
            // a valid production key cannot be mistaken for a malformed PEM.
            var rsa = RSA.Create();
            var keyBytes = File.ReadAllBytes(settings.PublicKeyPath);
            var keyText = Encoding.UTF8.GetString(keyBytes).Trim();
            try
            {
                if (keyText.Contains("BEGIN", StringComparison.Ordinal))
                {
                    if (keyText.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal))
                    {
                        using var certificate = X509Certificate2.CreateFromPem(keyText);
                        using var certificateRsa = certificate.GetRSAPublicKey()
                            ?? throw new CryptographicException("JWT public certificate does not contain an RSA key.");
                        rsa.ImportParameters(certificateRsa.ExportParameters(false));
                    }
                    else
                    {
                        rsa.ImportFromPem(keyText);
                    }
                }
                else
                {
                    try
                    {
                        rsa.ImportSubjectPublicKeyInfo(keyBytes, out _);
                    }
                    catch (CryptographicException)
                    {
                        rsa.ImportRSAPublicKey(keyBytes, out _);
                    }
                }
            }
            catch (CryptographicException) when (TryImportBase64PublicKey(rsa, keyText))
            {
                // Some secret backends store the DER payload as base64 text.
            }

            parameters.IssuerSigningKey = new RsaSecurityKey(rsa);
        }

        if (!string.IsNullOrWhiteSpace(settings.EcdsaPublicKeyPath) &&
            !settings.EcdsaPublicKeyPath.Contains("${", StringComparison.Ordinal) &&
            File.Exists(settings.EcdsaPublicKeyPath))
        {
            // Accepted in addition to the RSA key above and the JWKS keys. Only a
            // P-256 key is meaningful here because only ES256 is a valid algorithm.
            var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(File.ReadAllText(settings.EcdsaPublicKeyPath));
            parameters.IssuerSigningKeys = [new ECDsaSecurityKey(ecdsa)];
        }

        var encryptionRsa = LoadRsaPrivateKey(settings.EncryptionPrivateKey, settings.EncryptionPrivateKeyPath);
        if (encryptionRsa is not null)
        {
            // Export/import via parameters to guarantee full private key material is preserved
            // across RSA implementation boundaries (RSAOpenSsl / RSACng).
            var rsaParams = encryptionRsa.ExportParameters(true);
            var decryptionRsa = RSA.Create(rsaParams);
            var decryptionKey = new RsaSecurityKey(decryptionRsa);
            var oidcDecryptionKey = new RsaSecurityKey(decryptionRsa)
            {
                KeyId = "oidc-encryption-v1"
            };
            var jwtDecryptionKey = new RsaSecurityKey(decryptionRsa)
            {
                KeyId = "jwt-encryption-v1"
            };
            var decryptionKeys = new[] { decryptionKey, oidcDecryptionKey, jwtDecryptionKey };

            // Register via multiple mechanisms for resilience:
            // - TokenDecryptionKey: direct single-key fallback
            // - TokenDecryptionKeys: multi-key list
            // - TokenDecryptionKeyResolver: dynamic lookup (called per-request)
            parameters.TokenDecryptionKey = decryptionKey;
            parameters.TokenDecryptionKeys = decryptionKeys;
            parameters.TokenDecryptionKeyResolver = (token, securityToken, kid, validationParameters) =>
                decryptionKeys;
        }

        return parameters;
    }

    private static bool TryImportBase64PublicKey(RSA rsa, string value)
    {
        try
        {
            var decoded = Convert.FromBase64String(value);
            try
            {
                rsa.ImportSubjectPublicKeyInfo(decoded, out _);
            }
            catch (CryptographicException)
            {
                rsa.ImportRSAPublicKey(decoded, out _);
            }

            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static RSA? LoadRsaPrivateKey(string? pem, string? path)
    {
        var material = !string.IsNullOrWhiteSpace(pem) && !pem.Contains("${", StringComparison.Ordinal)
            ? pem
            : !string.IsNullOrWhiteSpace(path) && File.Exists(path)
                ? File.ReadAllText(path)
                : new[]
                {
                    "/etc/hishop/certs/jwt-encryption-private-key.pem",
                    "/etc/hishop/certs/oidc-encryption-private-key.pem",
                    Path.Combine(AppContext.BaseDirectory, "Certificates", "jwt-encryption-private-key.pem"),
                    Path.Combine(AppContext.BaseDirectory, "Certificates", "oidc-encryption-private-key.pem")
                }
                .Where(File.Exists)
                .Select(File.ReadAllText)
                .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(material)) return null;

        var rsa = RSA.Create();
        rsa.ImportFromPem(material);
        return rsa;
    }

    private static TokenValidationParameters CreateSymmetricValidationParameters(JwtAuthenticationOptions settings) =>
        new()
        {
            ValidateIssuer = true,
            ValidateAudience = !string.IsNullOrEmpty(settings.Audience),
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = settings.Issuer,
            ValidAudience = settings.Audience,
            RoleClaimType = "role",
            NameClaimType = "sub",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.Key!)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromMinutes(Math.Max(0, settings.ClockSkewMinutes))
        };

    private static string[] BuildValidAudiences(JwtAuthenticationOptions settings)
    {
        if (settings.RuntimeIdentityEnabled)
            return string.IsNullOrWhiteSpace(settings.Audience) ? [] : [settings.Audience];

        var audiences = new HashSet<string>(StringComparer.Ordinal)
        {
            settings.Audience ?? "His.Hope",
            "his-hope-services",
            "His.Hope",
            "commerce-api",
        };

        foreach (var audience in settings.AdditionalAudiences)
        {
            if (!string.IsNullOrWhiteSpace(audience))
                audiences.Add(audience.Trim());
        }

        return audiences.ToArray();
    }
}
