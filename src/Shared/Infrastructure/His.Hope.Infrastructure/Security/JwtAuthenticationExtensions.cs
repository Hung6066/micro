using System.Security.Cryptography;
using His.Hope.AspNetCore.Authentication.Revocation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace His.Hope.Infrastructure.Security;

public static class JwtAuthenticationExtensions
{
    public static IServiceCollection AddHisHopeJwtAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var symmetricKey = configuration["Jwt:Key"];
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

        var useOidc = runtimeIdentityEnabled || string.IsNullOrWhiteSpace(symmetricKey);

        services.AddHttpClient("HisHopeJwtBackchannel", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(
                configuration.GetValue("Jwt:BackchannelTimeoutSeconds", 10));
        });

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.RequireHttpsMetadata = !configuration.GetValue<bool>("Jwt:AllowHttp", false);

            if (useOidc)
            {
                var authority = runtimeIssuer ?? configuration["Jwt:Authority"]
                    ?? "http://identityservice:5001";

                options.Authority = authority;
                options.RequireHttpsMetadata = runtimeIdentityEnabled || options.RequireHttpsMetadata;
                options.MetadataAddress = runtimeIssuer is not null
                    ? $"{runtimeIssuer.TrimEnd('/')}/.well-known/openid-configuration"
                    : configuration["Jwt:MetadataAddress"]
                    ?? $"{authority.TrimEnd('/')}/.well-known/openid-configuration";
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = runtimeIssuer ?? configuration["Jwt:Issuer"] ?? "His.Hope.IdentityService",
                    ValidAudience = runtimeAudience ?? configuration["Jwt:Audience"] ?? "His.Hope",
                    // ES256 is accepted alongside RS256 so IdentityService can sign some
                    // clients' tokens with its P-256 key (published in the JWKS this
                    // handler reads from MetadataAddress) without breaking validation here.
                    ValidAlgorithms = new[] { SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256 },
                    ClockSkew = TimeSpan.FromMinutes(configuration.GetValue("Jwt:ClockSkewMinutes", 1)),
                };
            }
            else
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = !string.IsNullOrEmpty(configuration["Jwt:Audience"]),
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = configuration["Jwt:Issuer"],
                    ValidAudience = configuration["Jwt:Audience"],
                    IssuerSigningKey = new SymmetricSecurityKey(
                        System.Text.Encoding.UTF8.GetBytes(symmetricKey!)),
                    ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
                    ClockSkew = TimeSpan.FromMinutes(configuration.GetValue("Jwt:ClockSkewMinutes", 1)),
                };
            }

            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;

                    if (!string.IsNullOrEmpty(accessToken) &&
                        path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Token = accessToken;
                    }

                    return Task.CompletedTask;
                },
                OnAuthenticationFailed = context =>
                {
                    var logger = context.HttpContext.RequestServices
                        .GetRequiredService<ILogger<JwtBearerHandler>>();
                    logger.LogWarning(context.Exception,
                        "JWT authentication failed for {RemoteIp}",
                        context.HttpContext.Connection.RemoteIpAddress);
                    return Task.CompletedTask;
                },
                OnTokenValidated = async context =>
                {
                    // Platform-wide revocation: blacklisted jti, the user's "revoked before"
                    // time and a remote sign-out of the token's known device, read from
                    // IdentityService's Redis keys (shared with His.Hope.AspNetCore).
                    await TokenRevocationValidator.ValidateTokenAsync(context);
                    if (context.Result is { Failure: not null })
                        return;

                    var logger = context.HttpContext.RequestServices
                        .GetRequiredService<ILogger<JwtBearerHandler>>();
                    logger.LogInformation(
                        "JWT token validated for user {UserId}, jti={Jti}",
                        context.Principal?.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Subject)?.Value,
                        context.Principal?.FindFirst("jti")?.Value);
                },
                OnChallenge = context =>
                {
                    TokenRevocationValidator.ApplyChallenge(context);
                    var logger = context.HttpContext.RequestServices
                        .GetRequiredService<ILogger<JwtBearerHandler>>();
                    logger.LogWarning(
                        "JWT challenge issued for {RemoteIp}, error: {Error}",
                        context.HttpContext.Connection.RemoteIpAddress,
                        context.Error);
                    return Task.CompletedTask;
                }
            };
        });

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IHttpClientFactory>((options, httpClientFactory) =>
            {
                if (useOidc)
                    options.Backchannel = httpClientFactory.CreateClient("HisHopeJwtBackchannel");
            });

        services.AddHisHopeTokenRevocationCheck(configuration);
        services.AddHisHopeTokenRevocationStore();
        services.AddAuthorization();

        return services;
    }

    /// <summary>Claim of IdentityService access tokens issued to a known (signed-in) device.</summary>
    public const string KnownDeviceClaim = His.Hope.SharedKernel.Protocol.IdentityRevocationKeys.KnownDeviceClaim;

    /// <summary>True when the token's iat is at or before <paramref name="revokedAtUtc"/> (whole seconds).</summary>
    public static bool IsIssuedAtOrBefore(System.Security.Claims.ClaimsPrincipal? principal, DateTime revokedAtUtc)
    {
        var iatClaim = principal?.FindFirst("iat")?.Value;
        if (!long.TryParse(iatClaim, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var iatUnix))
            return true;
        var revokedUnix = new DateTimeOffset(DateTime.SpecifyKind(revokedAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return iatUnix <= revokedUnix;
    }

    public static IServiceCollection AddHisHopeTokenBlacklist(
        this IServiceCollection services)
    {
        services.AddSingleton<ITokenBlacklistService, TokenBlacklistService>();
        return services;
    }

    private static RsaSecurityKey LoadRsaPublicKey(IConfiguration configuration)
    {
        var vaultKey = configuration["Jwt:RsaPublicKey"];
        if (!string.IsNullOrEmpty(vaultKey))
        {
            var rsa = RSA.Create();
            try
            {
                rsa.ImportRSAPublicKey(Convert.FromBase64String(vaultKey), out _);
            }
            catch
            {
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(vaultKey), out _);
            }
            return new RsaSecurityKey(rsa);
        }

        var publicKeyPath = configuration["Jwt:RsaPublicKeyPath"];
        if (!string.IsNullOrEmpty(publicKeyPath) && File.Exists(publicKeyPath))
        {
            var rsa = RSA.Create();
            var pemBytes = File.ReadAllBytes(publicKeyPath);
            try
            {
                rsa.ImportRSAPublicKey(pemBytes, out _);
            }
            catch
            {
                rsa.ImportSubjectPublicKeyInfo(pemBytes, out _);
            }
            return new RsaSecurityKey(rsa);
        }

        var searchPaths = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Certificates", "jwt-public-key.pem"),
            "/certs/jwt-public-key.pem",
            "jwt-public-key.pem"
        };

        foreach (var path in searchPaths)
        {
            if (File.Exists(path))
            {
                var rsa = RSA.Create();
                var pemBytes = File.ReadAllBytes(path);
                try
                {
                    rsa.ImportRSAPublicKey(pemBytes, out _);
                }
                catch
                {
                    rsa.ImportSubjectPublicKeyInfo(pemBytes, out _);
                }
                return new RsaSecurityKey(rsa);
            }
        }

        var devRsa = RSA.Create(2048);
        var devKey = new RsaSecurityKey(devRsa);

        var dir = Path.Combine(AppContext.BaseDirectory, "Certificates");
        Directory.CreateDirectory(dir);
        var pubPath = Path.Combine(dir, "jwt-public-key.pem");
        if (!File.Exists(pubPath))
        {
            File.WriteAllBytes(pubPath, devRsa.ExportRSAPublicKey());
        }

        return devKey;
    }
}
