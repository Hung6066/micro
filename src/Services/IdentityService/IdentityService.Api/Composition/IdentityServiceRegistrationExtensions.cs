using His.Hope.AspNetCore;
using His.Hope.Contracts.Identity;
using His.Hope.Validation;
using His.Hope.ServiceDefaults;
using His.Hope.Persistence;
using His.Hope.Observability;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using His.Hope.Bff.Core.Authentication;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Api.Jobs;
using His.Hope.IdentityService.Api.Services;
using His.Hope.SharedKernel.Authorization;
using His.Hope.IdentityService.Api.Configuration;
using His.Hope.IdentityService.Api.Handlers;
using His.Hope.Configuration;
using His.Hope.SharedKernel.Protocol;
using His.Hope.IdentityService.Application;
using His.Hope.IdentityService.Application.Conglomerate;
using His.Hope.IdentityService.Application.OpenIddict;
using His.Hope.IdentityService.Application.DTOs;
using His.Hope.IdentityService.Application.Assurance;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Application.Services;
using His.Hope.IdentityService.Application.Scim;
using His.Hope.IdentityService.Application.Provisioning;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.IdentityService.Infrastructure.Facility;
using His.Hope.IdentityService.Infrastructure.Provisioning;
using His.Hope.Infrastructure;
using His.Hope.Infrastructure.Audit;
using His.Hope.Infrastructure.Caching;
using His.Hope.Infrastructure.Contracts;
using His.Hope.Infrastructure.Middleware;
using His.Hope.Infrastructure.Observability;
using His.Hope.Infrastructure.Locking;
using His.Hope.Infrastructure.Security;
using His.Hope.Authorization;
using MediatR;
using OpenIddictEntityFrameworkCore = OpenIddict.EntityFrameworkCore.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.MvcCore.Configuration;
using ITfoxtec.Identity.Saml2.MvcCore;
using ITfoxtec.Identity.Saml2.Schemas.Metadata;
using Microsoft.EntityFrameworkCore;
using His.Hope.Infrastructure.DataLifecycle;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Enrichers.Span;
using StackExchange.Redis;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;

namespace His.Hope.IdentityService.Api.Composition;

public static class IdentityServiceRegistrationExtensions
{
    /// <summary>Authorization policy for <see cref="IdentityApiRoutes.OpenShipConsoleAccess"/>.</summary>
    public const string OpenShipConsoleAccessPolicy = "OpenShipConsoleAccess";

    /// <summary>Authorization policy for <see cref="IdentityApiRoutes.OpenShipAgentRootCertificate"/>.</summary>
    public const string OpenShipAgentRootCertificatePolicy = "OpenShipAgentRootCertificate";

    /// <summary>Authorization policy for the automated agent root grant revocation endpoints.</summary>
    public const string OpenShipAgentRootRevokePolicy = "OpenShipAgentRootRevoke";

    /// <summary>Authorization policy for <see cref="IdentityApiRoutes.OpenShipHostIntegrityApprovals"/>.</summary>
    public const string OpenShipHostIntegrityApprovalsPolicy = "OpenShipHostIntegrityApprovals";

    /// <summary>Authorization policy for the db-access-gateway workload API (<see cref="IdentityApiRoutes.DbAccessGateway"/>).</summary>
    public const string OpenShipDbAccessGatewayPolicy = "OpenShipDbAccessGateway";

    /// <summary>Authorization policy for automated revocation of database access grants (Zero Trust 3.4).</summary>
    public const string OpenShipDbAccessRevokePolicy = "OpenShipDbAccessRevoke";

    public static void AddIdentityService(this WebApplicationBuilder builder)
    {
        builder.AddPodAddressHostFiltering();
        builder.Services.AddOptions<PushProviderOptions>()
            .Bind(builder.Configuration.GetSection("PushProviders"))
            .PostConfigure<ILogger<PushProviderOptions>>((options, logger) =>
            {
                if (string.IsNullOrWhiteSpace(options.FirebaseCredentialsJson) &&
                    !string.IsNullOrWhiteSpace(options.FirebaseCredentialsFile) &&
                    File.Exists(options.FirebaseCredentialsFile))
                {
                    options.FirebaseCredentialsJson = File.ReadAllText(options.FirebaseCredentialsFile);
                }
                if (string.IsNullOrWhiteSpace(options.FirebaseCredentialsSecretPath))
                    options.FirebaseCredentialsSecretPath = builder.Configuration["ExternalProviders:Firebase:CredentialsSecretPath"] ?? string.Empty;
                if (string.IsNullOrWhiteSpace(options.FirebaseCredentialsSecretKey))
                    options.FirebaseCredentialsSecretKey = builder.Configuration["ExternalProviders:Firebase:CredentialsSecretKey"] ?? "credentials_json";
                if (!options.HasFirebaseConfiguration)
                    logger.LogWarning("Firebase push is unavailable until provider credentials are configured");
                if (options.ApnsEnabled && !options.HasApnsConfiguration)
                    logger.LogWarning("APNs push is unavailable until provider credentials are configured");
            })
            .Validate(options => !builder.Environment.IsProduction() || !options.Validate(allowUnconfigured: true).Any(),
                "Production push provider configuration is invalid or incomplete")
            .ValidateOnStart();

        builder.Services.AddSingleton(sp => new Fido2NetLib.Fido2(new Fido2NetLib.Fido2Configuration
        {
            ServerDomain = builder.Configuration["Passkeys:RpId"] ?? new Uri(builder.Configuration["OpenIddict:Issuer"] ?? "https://localhost").Host,
            ServerName = builder.Configuration["Passkeys:RpName"] ?? "Nacoms",
            Origins = new HashSet<string>(builder.Configuration.GetSection("Passkeys:Origins").Get<string[]>() ?? new[] { builder.Configuration["OpenIddict:Issuer"] ?? "https://localhost" })
        }));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<SoftDeleteInterceptor>();
        builder.Services.AddScoped<SamlRuntimeConfigurationService>();
        builder.Services.AddScoped<His.Hope.IdentityService.Application.Interfaces.IEmailSender, ConfiguredEmailSender>();
        builder.Services.AddOptions<His.Hope.IdentityService.Api.Endpoints.BuyerAccountProvisioningOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Api.Endpoints.BuyerAccountProvisioningOptions.SectionName));
        builder.Services.AddOptions<His.Hope.IdentityService.Api.Endpoints.SupportElevationVerificationOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Api.Endpoints.SupportElevationVerificationOptions.SectionName));
        builder.Services.AddScoped<IPushDeliveryService, PushDeliveryService>();
        builder.Services.AddScoped<OidcLoginCompletionService>();
        builder.Services.AddScoped<LoginAttemptGuard>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<PushNotificationOutboxWorker>();
        // Unfamiliar-device sign-in: approximate location (Cloudflare headers behind a trusted
        // proxy; a GeoIP resolver can replace it) and the queued security e-mails.
        builder.Services.AddSingleton<His.Hope.IdentityService.Application.KnownDevices.IApproximateLocationResolver,
            His.Hope.IdentityService.Application.KnownDevices.CloudflareApproximateLocationResolver>();
        builder.Services.AddSingleton<His.Hope.IdentityService.Api.KnownDevices.IdentityEmailDeliveryStatus>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<His.Hope.IdentityService.Api.KnownDevices.IdentityEmailOutboxWorker>();
        builder.Services.BindConfig<Saml2Configuration>(builder.Configuration, "Saml2", (services, configuration) =>
        {
            configuration.DetectReplayedTokens = true;
            configuration.AudienceRestricted = true;
            if (!string.IsNullOrWhiteSpace(configuration.Issuer))
                configuration.AllowedAudienceUris.Add(configuration.Issuer);
            if (builder.Configuration.GetValue("Saml2:Enabled", false))
            {
                var metadata = builder.Configuration["Saml2:IdPMetadata"];
                if (string.IsNullOrWhiteSpace(metadata) || metadata.Contains("${", StringComparison.Ordinal))
                    throw new InvalidOperationException("Saml2:IdPMetadata is required when SAML federation is enabled");
                var descriptor = new EntityDescriptor();
                descriptor.ReadIdPSsoDescriptorFromUrlAsync(services.GetRequiredService<IHttpClientFactory>(), new Uri(metadata))
                    .GetAwaiter().GetResult();
                var idp = descriptor.IdPSsoDescriptor ?? throw new InvalidOperationException("SAML IdP metadata has no IdPSSODescriptor");
                configuration.AllowedIssuer = descriptor.EntityId;
                configuration.SingleSignOnDestination = idp.SingleSignOnServices.First().Location;
                foreach (var certificate in idp.SigningCertificates.Where(c => c.NotAfter > DateTime.UtcNow))
                    configuration.SignatureValidationCertificates.Add(certificate);
                if (configuration.SignatureValidationCertificates.Count == 0)
                    throw new InvalidOperationException("SAML IdP metadata has no valid signing certificate");
                configuration.CertificateValidationMode = System.ServiceModel.Security.X509CertificateValidationMode.Custom;
                configuration.CustomCertificateValidator = new MetadataCertificateValidator(
                    configuration.SignatureValidationCertificates);
            }
            return configuration;
        });
        builder.Services.AddSaml2();
        builder.Services.AddControllersWithViews();

        builder.Host.UseSerilog((context, config) =>
            config.ReadFrom.Configuration(context.Configuration)
                        .Enrich.WithSpan()
                        .Destructure.With<His.Hope.Infrastructure.Logging.PhiDestructuringPolicy>()
                        .Enrich.WithProperty("service", "identity-service"));

        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
        builder.Services.AddHisHopeContractProblemDetails();

        builder.Services.AddDbContext<IdentityDbContext>((serviceProvider, options) =>
            options.UseHisHopeNpgsql(serviceProvider, builder.Configuration, "IdentityDb")
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(serviceProvider.GetRequiredService<SoftDeleteInterceptor>()));
        builder.Services.AddHisHopeDatabasePerformance(builder.Configuration);
        builder.Services.AddHisHopeMigrationRunner<IdentityDbContext>();
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<IdentityDbContext>());
        builder.Services.AddScoped<IOidcConsentService, OidcConsentService>();

        builder.Services.AddHisHopeServicePlatform(builder.Configuration, "identity-service");

        // IdentityService user-management requests do not use distributed locks, so keep
        // MediatR off Redis here to avoid an unnecessary IConnectionMultiplexer dependency.
        builder.Services.AddSingleton<ILockManager, NoOpLockManager>();
        builder.Services.AddSingleton<IdentityRedisLock>();
        builder.Services.AddSingleton<IUserSessionTracker, UserSessionTracker>();

        builder.Services.AddIdentityCore<User>(options =>
        {
            options.Password.RequireDigit = true;
            options.Password.RequiredLength = builder.Environment.IsProduction() ? 14 : 8;
            options.Password.RequireNonAlphanumeric = true;
            options.User.RequireUniqueEmail = true;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = builder.Environment.IsProduction() ? 5 : 10;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            if (builder.Environment.IsProduction())
            {
                options.SignIn.RequireConfirmedEmail = true;
                options.SignIn.RequireConfirmedAccount = true;
            }
        })
        .AddRoles<His.Hope.IdentityService.Domain.Entities.Role>()
        .AddEntityFrameworkStores<IdentityDbContext>()
            .AddDefaultTokenProviders();

        builder.Services.AddScoped<SignInManager<User>>();

        // SECURITY: JWT authentication with RSA public key validation
        His.Hope.AspNetCore.Authentication.JwtAuthenticationExtensions.AddHisHopeJwtAuthentication(builder.Services, builder.Configuration);
        // This service is the issuer: validate with its own OpenIddict keys, not a self HTTP download.
        builder.Services.AddSingleton<Microsoft.Extensions.Options.IPostConfigureOptions<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>,
            LocalIssuerJwtBearerConfiguration>();

        // Policy scheme: use JWT for API calls (Authorization header), cookie for browser.
        // This allows both cookie-based browser sessions and JWT-based API auth to coexist.
        const string policyScheme = "HisHope.BrowserOrApi";
        builder.Services.AddAuthentication(options =>
        {
            options.DefaultScheme = policyScheme;
            options.DefaultAuthenticateScheme = policyScheme;
            options.DefaultChallengeScheme = policyScheme;
            options.DefaultSignInScheme = IdentityConstants.ApplicationScheme;
        })
         .AddPolicyScheme(policyScheme, policyScheme, options =>
         {
             options.ForwardDefaultSelector = context =>
             {
                 // Interactive OIDC/browser endpoints must redirect to the
                 // server-rendered login page. API endpoints keep bearer 401s.
                 if (context.Request.Path.StartsWithSegments("/connect") ||
                     context.Request.Path.StartsWithSegments("/Account"))
                     return IdentityConstants.ApplicationScheme;
                 // Browser SSO probes must stay on the Identity cookie even when
                 // a stale hishop_sid injects a failing Authorization header.
                 if (context.Request.Path.StartsWithSegments("/api/v1/auth/session-status") ||
                     context.Request.Path.StartsWithSegments("/api/v1/auth/session/exchange"))
                     return IdentityConstants.ApplicationScheme;
                 // API bearer tokens use the shared RSA/JWS/JWE validator. This
                 // handles both OpenIddict access tokens and the BFF session
                 // token without relying on a proxy-specific header surviving
                 // every reverse-proxy path.
                 if (context.Request.Headers.ContainsKey("Authorization"))
                     return JwtBearerDefaults.AuthenticationScheme;
                 // An ended hishop_sid session on an API path answers 401 so the
                 // browser re-exchanges its session. The Identity cookie would
                 // authenticate it without admin claims and turn it into a 403.
                 if (context.Request.Path.StartsWithSegments("/api") &&
                     BrowserSessionBridge.IsExpired(context))
                     return JwtBearerDefaults.AuthenticationScheme;
                 // Browser requests → cookie
                 return IdentityConstants.ApplicationScheme;
             };
         })
         .AddCookie(IdentityConstants.ApplicationScheme, options =>
         {
             options.Cookie.Name = "hishop_auth";
             options.Cookie.HttpOnly = true;
             options.Cookie.SameSite = SameSiteMode.Lax;
             options.Cookie.SecurePolicy = builder.Environment.IsProduction()
                 ? CookieSecurePolicy.Always
                 : CookieSecurePolicy.SameAsRequest;
             options.LoginPath = "/Account/Login";
             // SECURITY: bounded, non-sliding SSO session. The framework default is a
             // 14-day sliding cookie, which outlives every other session limit here.
             options.ExpireTimeSpan = builder.Configuration.GetValue("Authentication:CookieLifetime", TimeSpan.FromHours(8));
             options.SlidingExpiration = false;
             options.Events.OnValidatePrincipal =
                 His.Hope.IdentityService.Api.Middleware.SecurityVersionMiddleware.ValidateCookiePrincipalAsync;
             options.Events.OnRedirectToLogin = context =>
             {
                 if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
                     context.Request.Path.StartsWithSegments("/scim", StringComparison.OrdinalIgnoreCase))
                 {
                     context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                     return Task.CompletedTask;
                 }

                 context.Response.Redirect(context.RedirectUri);
                 return Task.CompletedTask;
             };
             options.Events.OnRedirectToAccessDenied = context =>
             {
                 if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                 {
                     context.Response.StatusCode = StatusCodes.Status403Forbidden;
                     return Task.CompletedTask;
                 }

                 context.Response.Redirect(context.RedirectUri);
                 return Task.CompletedTask;
             };
         })
         .AddCookie(IdentityConstants.ExternalScheme, options =>
         {
             // The external cookie only carries the upstream identity from the
             // provider callback to account resolution; it must not linger.
             options.Cookie.HttpOnly = true;
             options.Cookie.SecurePolicy = builder.Environment.IsProduction()
                 ? CookieSecurePolicy.Always
                 : CookieSecurePolicy.SameAsRequest;
             options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
             options.SlidingExpiration = false;
         });

        // SSO cookie sharing is opt-in. Production deployments must configure the exact parent domain.
        var authCookieDomain = builder.Configuration["Authentication:CookieDomain"];
        if (!string.IsNullOrWhiteSpace(authCookieDomain))
        {
            builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                options => options.Cookie.Domain = authCookieDomain);
        }

        // ─── External Identity Providers (Federation) ───
        var googleClientId = builder.Configuration["Authentication:Google:ClientId"];
        var googleClientSecret = builder.Configuration["Authentication:Google:ClientSecret"];
        if (!string.IsNullOrEmpty(googleClientId) && !string.IsNullOrEmpty(googleClientSecret))
        {
            builder.Services.AddAuthentication()
                .AddGoogle(options =>
                {
                    options.ClientId = googleClientId;
                    options.ClientSecret = googleClientSecret;
                    options.SaveTokens = true;
                    options.SignInScheme = IdentityConstants.ExternalScheme;
                });
        }

        var msClientId = builder.Configuration["Authentication:Microsoft:ClientId"];
        var msClientSecret = builder.Configuration["Authentication:Microsoft:ClientSecret"];
        if (!string.IsNullOrEmpty(msClientId) && !string.IsNullOrEmpty(msClientSecret))
        {
            builder.Services.AddAuthentication()
                .AddMicrosoftAccount(options =>
                {
                    options.ClientId = msClientId;
                    options.ClientSecret = msClientSecret;
                    options.SaveTokens = true;
                    options.SignInScheme = IdentityConstants.ExternalScheme;
                });
        }

        // Enterprise Microsoft Entra ID federation. This is intentionally a
        // separate scheme from the consumer MicrosoftAccount handler so tenant,
        // issuer and scopes cannot be confused at login time.
        var entraClientId = builder.Configuration["Authentication:Entra:ClientId"];
        var entraClientSecret = builder.Configuration["Authentication:Entra:ClientSecret"];
        var entraAuthority = builder.Configuration["Authentication:Entra:Authority"];
        if (!string.IsNullOrWhiteSpace(entraClientId) &&
            !string.IsNullOrWhiteSpace(entraClientSecret) &&
            Uri.TryCreate(entraAuthority, UriKind.Absolute, out _))
        {
            builder.Services.AddAuthentication()
                .AddOpenIdConnect("Entra", options =>
                {
                    options.SignInScheme = IdentityConstants.ExternalScheme;
                    options.Authority = entraAuthority;
                    options.ClientId = entraClientId;
                    options.ClientSecret = entraClientSecret;
                    options.ResponseType = "code";
                    options.UsePkce = true;
                    options.SaveTokens = false;
                    options.GetClaimsFromUserInfoEndpoint = true;
                    options.Scope.Clear();
                    options.Scope.Add("openid");
                    options.Scope.Add("profile");
                    options.Scope.Add("email");
                    options.TokenValidationParameters.NameClaimType = "name";
                    options.TokenValidationParameters.RoleClaimType = "roles";
                });
        }

        // Configured external OIDC sources are isolated schemes. Names are
        // validated before registration so an upstream cannot select an
        // arbitrary authentication handler through the callback route.
        foreach (var source in builder.Configuration.GetSection("Authentication:ExternalSources").GetChildren())
        {
            var name = source["Name"];
            var authority = source["Authority"];
            var clientId = source["ClientId"];
            var clientSecret = source["ClientSecret"];
            if (string.IsNullOrWhiteSpace(name) || !System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z][A-Za-z0-9_-]{1,31}$") ||
                !Uri.TryCreate(authority, UriKind.Absolute, out var sourceAuthority) || sourceAuthority.Scheme != Uri.UriSchemeHttps ||
                string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
                continue;
            builder.Services.AddAuthentication().AddOpenIdConnect(name, options =>
            {
                options.SignInScheme = IdentityConstants.ExternalScheme;
                options.Authority = sourceAuthority.ToString().TrimEnd('/');
                options.ClientId = clientId;
                options.ClientSecret = clientSecret;
                options.ResponseType = "code";
                options.UsePkce = true;
                options.SaveTokens = false;
                options.GetClaimsFromUserInfoEndpoint = true;
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.Scope.Add("email");
            });
        }

        // SECURITY: Token blacklist service for JWT revocation
        builder.Services.AddHisHopeTokenBlacklist();

        // SECURITY: Register permission-based authorization policies
        builder.Services.AddHisHopeAuthorization();
        builder.Services.PostConfigure<Microsoft.AspNetCore.Authorization.AuthorizationOptions>(options =>
        {
            // Identity registers explicit authorization on secured routes. The
            // shared fallback policy rejects anonymous browser probes such as
            // /session-status whenever a stale BFF cookie injects bearer auth.
            options.FallbackPolicy = null;
        });
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("OpenShipManagedClients", policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var principal = context.User;
                    var isWorkload = string.Equals(
                        principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    var clientId = principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                        ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
                    var hasScope = principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                        .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                        .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .Contains(IdentityApiRoutes.OpenShipClientReconcileScope, StringComparer.Ordinal);
                    return isWorkload && !string.IsNullOrWhiteSpace(clientId) && hasScope;
                }));
        // OpenShip console gateway: a workload principal with a client id and
        // the dedicated console-access scope. Human tokens never qualify.
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(OpenShipConsoleAccessPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var principal = context.User;
                    var isWorkload = string.Equals(
                        principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    var clientId = principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                        ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
                    var hasScope = principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                        .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                        .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .Contains(IdentityApiRoutes.OpenShipConsoleAccessScope, StringComparer.Ordinal);
                    return isWorkload && !string.IsNullOrWhiteSpace(clientId) && hasScope;
                }));
        // Host integrity check on every OpenShip host: a workload principal with a client id and
        // the dedicated scope reads approved drift fingerprints. Human tokens never qualify.
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(OpenShipHostIntegrityApprovalsPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var principal = context.User;
                    var isWorkload = string.Equals(
                        principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    var clientId = principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                        ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
                    var hasScope = principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                        .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                        .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .Contains(IdentityApiRoutes.OpenShipHostIntegrityApprovalsScope, StringComparer.Ordinal);
                    return isWorkload && !string.IsNullOrWhiteSpace(clientId) && hasScope;
                }));
        // Agent root certificate fetcher on the K3s manager: a workload principal
        // with a client id and the dedicated scope. Human tokens never qualify.
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(OpenShipAgentRootCertificatePolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var principal = context.User;
                    var isWorkload = string.Equals(
                        principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    var clientId = principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                        ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
                    var hasScope = principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                        .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                        .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .Contains(IdentityApiRoutes.OpenShipAgentRootCertificateScope, StringComparer.Ordinal);
                    return isWorkload && !string.IsNullOrWhiteSpace(clientId) && hasScope;
                }));
        // Automated response: a workload principal with a client id and the
        // dedicated revoke scope. The certificate-fetch scope does not qualify,
        // and neither does any human token.
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(OpenShipAgentRootRevokePolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var principal = context.User;
                    var isWorkload = string.Equals(
                        principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    var clientId = principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                        ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
                    var hasScope = principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                        .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                        .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .Contains(IdentityApiRoutes.OpenShipAgentRootRevokeScope, StringComparer.Ordinal);
                    return isWorkload && !string.IsNullOrWhiteSpace(clientId) && hasScope;
                }));
        // db-access-gateway: a workload principal with a client id and the dedicated scope.
        // Human tokens never qualify (they use the /api/v1/admin/db-access BFF instead).
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(OpenShipDbAccessGatewayPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var principal = context.User;
                    var isWorkload = string.Equals(
                        principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    var clientId = principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                        ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
                    var hasScope = principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                        .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                        .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .Contains(IdentityApiRoutes.DbAccessGatewayScope, StringComparer.Ordinal);
                    return isWorkload && !string.IsNullOrWhiteSpace(clientId) && hasScope;
                }));
        // Automated response (3.4) for database access: a workload principal with the dedicated
        // revoke scope. The gateway scope does not qualify, and neither does any human token.
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(OpenShipDbAccessRevokePolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var principal = context.User;
                    var isWorkload = string.Equals(
                        principal.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    var clientId = principal.FindFirst(HisHopeProtocolConstants.Claims.ClientId)?.Value
                        ?? principal.FindFirst(HisHopeProtocolConstants.Claims.AuthorizedParty)?.Value;
                    var hasScope = principal.FindAll(HisHopeProtocolConstants.Claims.Scope)
                        .Concat(principal.FindAll(HisHopeProtocolConstants.Claims.Scp))
                        .SelectMany(claim => claim.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        .Contains(IdentityApiRoutes.OpenShipDbAccessRevokeScope, StringComparer.Ordinal);
                    return isWorkload && !string.IsNullOrWhiteSpace(clientId) && hasScope;
                }));
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("ScimM2M", policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context =>
                {
                    var hasScimScope = ScimAuthorization.HasProvisioningScope(context.User);
                    var hasClientIdentity = context.User.HasClaim(claim =>
                        claim.Type is HisHopeProtocolConstants.Claims.ClientId or HisHopeProtocolConstants.Claims.AuthorizedParty
                        && !string.IsNullOrWhiteSpace(claim.Value));
                    var isWorkload = string.Equals(
                        context.User.FindFirst(AuthorizationConstants.Claims.PrincipalType)?.Value,
                        AuthorizationConstants.PrincipalTypes.Workload,
                        StringComparison.Ordinal);
                    if (hasScimScope && hasClientIdentity && isWorkload)
                        return true;

                    // Preserve existing integration-test/admin workflow only in
                    // non-production environments; production is M2M-only.
                    var http = context.Resource as HttpContext;
                    var environment = http?.RequestServices.GetService<IHostEnvironment>();
                    return environment?.IsDevelopment() == true ||
                           environment?.EnvironmentName == "Testing" && context.User.IsInRole("Admin");
                }));
        builder.Services.AddAuthorizationBuilder()
            .AddPolicy("ScimM2MRead", policy => policy.RequireAssertion(context =>
                ScimAuthorization.HasScope(context.User, ScimAuthorization.ReadScope) ||
                ScimAuthorization.HasScope(context.User, ScimAuthorization.WriteScope)))
            .AddPolicy("ScimM2MWrite", policy => policy.RequireAssertion(context =>
                ScimAuthorization.HasScope(context.User, ScimAuthorization.WriteScope)));

        // SECURITY: Facility/tenant boundary — scoped FacilityContext + authorization handler
        builder.Services.AddFacilityBoundary();
        builder.Services.AddScoped<JwtTokenGenerator>();
        builder.Services.AddScoped<IIdentityService, His.Hope.IdentityService.Infrastructure.Services.IdentityService>();
        builder.Services.AddHisHopeExternalHttpClient(
            "security-signals",
            "identity.security-signals",
            client => client.Timeout = TimeSpan.FromSeconds(10));
        builder.Services.AddHisHopeExternalHttpClient(
            "directory-provisioning",
            "identity.directory-provisioning",
            client => client.Timeout = TimeSpan.FromSeconds(15));
        builder.Services.AddScoped<IProvisioningTarget, ScimOutboundProvisioningTarget>();
        builder.Services.AddScoped<IProvisioningTarget, EntraOutboundProvisioningTarget>();
        builder.Services.AddScoped<IProvisioningTarget, GoogleWorkspaceProvisioningTarget>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<DirectoryProvisioningDispatcher>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<SecuritySignalDispatcher>();
        builder.Services.AddScoped<TotpService>();
        builder.Services.AddScoped<RecoveryCodeService>();
        builder.Services.AddScoped<IdentityBrokerService>();
        builder.Services.AddScoped<BulkUserImportService>();
        builder.Services.AddScoped<TenantProvisioningWorkflow>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<TenantProvisioningConsumer>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<TenantProvisioningOutboxDispatcher>();

        // CORS for browser SPAs on separate localhost ports (BFF cookie + session exchange).
        builder.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
            {
                var configuredOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
                var productionOrigins = configuredOrigins.Length > 0
                    ? configuredOrigins
                    : new[] { "https://app.his-hope.vn", "https://dashboard.his-hope.vn", "https://admin.his-hope.vn" };

                policy
                    .AllowCredentials()
                    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS");

                if (builder.Environment.IsProduction())
                {
                    policy.WithOrigins(productionOrigins)
                        .WithHeaders(
                            HisHopeProtocolConstants.Headers.Authorization,
                            HisHopeProtocolConstants.Headers.Dpop,
                            HisHopeProtocolConstants.Headers.ContentType,
                            HisHopeProtocolConstants.Headers.CsrfToken,
                            HisHopeProtocolConstants.Headers.CorrelationId,
                            HisHopeProtocolConstants.Headers.AcceptLanguage,
                            HisHopeProtocolConstants.Headers.Timezone,
                            HisHopeProtocolConstants.Headers.Currency);
                }
                else
                {
                    // Dev/staging: allow any localhost port so new SPA apps (e.g. 4203)
                    // do not require a CORS whitelist edit for every preflight POST.
                    policy
                        .SetIsOriginAllowed(origin =>
                        {
                            if (string.IsNullOrWhiteSpace(origin))
                                return false;
                            if (origin.Equals("capacitor://localhost", StringComparison.OrdinalIgnoreCase))
                                return true;
                            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                                return false;
                            if (uri.Host is "localhost" or "127.0.0.1")
                                return true;
                            if (uri.Host.EndsWith(".his-hope.local", StringComparison.OrdinalIgnoreCase))
                                return true;
                            return configuredOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase);
                        })
                        .AllowAnyHeader();
                }
            });
        });

        // Configure rate limiting specifically for auth endpoints
        builder.Services.AddRateLimiter(options =>
        {
            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await context.HttpContext.Response.WriteAsJsonAsync(
                    new { errorCode = ApiErrorCodes.RateLimitExceeded }, cancellationToken);
            };
            string RateLimitKey(HttpContext context)
            {
                var configuredForwardedKey = context.Request.Headers["X-RateLimit-Key"].FirstOrDefault();
                if (builder.Configuration.GetValue("RateLimiting:TrustForwardedKey", false) &&
                    !string.IsNullOrWhiteSpace(configuredForwardedKey))
                    return configuredForwardedKey;
                return context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            }
            options.AddPolicy("auth", context =>
            {
                var key = RateLimitKey(context);
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitLimit", 30),
                    Window = TimeSpan.FromMinutes(1),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
            });
            options.AddPolicy("mfa", context =>
            {
                var key = RateLimitKey(context);
                return RateLimitPartition.GetFixedWindowLimiter($"mfa:{key}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = builder.Configuration.GetValue(
                        "RateLimiting:Mfa:PermitLimit",
                        builder.Configuration.GetValue("RateLimiting:MfaPermitLimit", 5)),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });
            // Interactive login and the HR feed get their own budgets. A per-address
            // limit is only meaningful when the address is the client's: if the request
            // came through a proxy that is not configured as trusted, every user would
            // share one bucket, so the limiter stands aside (per-account lockout still
            // applies) until ForwardedHeaders:KnownNetworks/KnownProxies is set.
            var trustedProxiesConfigured =
                builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").GetChildren().Any() ||
                builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").GetChildren().Any();
            bool ClientAddressIsResolved(HttpContext context) =>
                context.Connection.RemoteIpAddress is not null &&
                (trustedProxiesConfigured || !context.Request.Headers.ContainsKey("X-Forwarded-For"));
            RateLimitPartition<string> PerClient(HttpContext context, string name, int defaultPermits) =>
                ClientAddressIsResolved(context)
                    ? RateLimitPartition.GetFixedWindowLimiter($"{name}:{RateLimitKey(context)}", _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = builder.Configuration.GetValue($"RateLimiting:{name}:PermitLimit", defaultPermits),
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    })
                    : RateLimitPartition.GetNoLimiter($"{name}:unresolved");
            options.AddPolicy("login", context => PerClient(context, "Login", 20));
            options.AddPolicy("webhook", context => PerClient(context, "Webhook", 120));
            options.AddPolicy("scim", context =>
            {
                var key = RateLimitKey(context);
                return RateLimitPartition.GetFixedWindowLimiter($"scim:{key}", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = builder.Configuration.GetValue(
                        "RateLimiting:Scim:PermitLimit",
                        builder.Configuration.GetValue("RateLimiting:ScimPermitLimit", 60)),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });
            // Anonymous browser telemetry (errors/web vitals). Partitioned by the authenticated
            // subject when one is present on the context, otherwise by the client key.
            options.AddPolicy(His.Hope.IdentityService.Api.Endpoints.ClientTelemetryEndpoints.RateLimitPolicy, context =>
            {
                var key = His.Hope.IdentityService.Api.Endpoints.ClientTelemetryEndpoints.RateLimitPartitionKey(
                    context, RateLimitKey(context));
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = builder.Configuration.GetValue("RateLimiting:ClientTelemetry:PermitLimit", 30),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
            });
        });

        // SECURITY: Redis-backed refresh token store (replaces in-memory ConcurrentDictionary)
        builder.Services.AddSingleton<RedisRefreshTokenStore>();
        builder.Services.AddSingleton<IWorkloadSessionStore, RedisWorkloadSessionStore>();

        // Durable admin bulk/export jobs. Redis Streams provides at-least-once delivery;
        // job state and export results have bounded TTLs to avoid unbounded Redis growth.
        builder.Services.AddSingleton<RedisAdminJobStore>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<AdminJobWorker>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<SupportElevationExpiryWorker>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<OpenShipManagedClientTransitionExpiryWorker>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<AccessReviewExpiryWorker>();
        // Time-bound access requests: removes the roles an approval added once its window ends.
        builder.Services.AddScoped<His.Hope.IdentityService.Api.Services.AccessRequestGrantService>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<AccessRequestExpiryWorker>();
        // Zero Trust 3.6: quarterly review campaign (inactive unless AccessReviews:Quarterly:Enabled).
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<AccessReviewQuarterlyCampaignWorker>();
        // Zero Trust 3.7: scorecard as Prometheus gauges (ZeroTrust:Scorecard:MetricsEnabled, MetricsRefreshMinutes).
        builder.Services.AddSingleton<His.Hope.IdentityService.Api.Metrics.ZeroTrustScorecardMetrics>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<His.Hope.IdentityService.Api.Metrics.ZeroTrustScorecardMetricsService>();
        // Zero Trust 2.3: device posture gate (Security:DevicePosture:Mode, default Warn).
        builder.Services.AddScoped<His.Hope.IdentityService.Api.Authorization.OperatorDevicePostureGate>();
        builder.Services.AddScoped<His.Hope.IdentityService.Application.DevicePosture.IOperatorDevicePostureGate>(services =>
            services.GetRequiredService<His.Hope.IdentityService.Api.Authorization.OperatorDevicePostureGate>());
        if (builder.Configuration.GetValue("AUTHZ_OPENFGA_PERMISSION_SYNC_ENABLED", false))
        {
            builder.Services.AddHttpClient(OpenFgaPermissionProjection.HttpClientName);
            if (!builder.Environment.IsEnvironment("Testing"))
                builder.Services.AddHostedService<OpenFgaPermissionSyncWorker>();
        }

        // SECURITY: Binds tokens to (user_id, ip_hash, client_id) to prevent cross-IP replay attacks
        builder.Services.AddSingleton<TokenBindingService>();

        builder.Services.Configure<ConglomerateOptions>(
            builder.Configuration.GetSection(ConglomerateOptions.SectionName));
        // Client ids contain hyphens, which orchestrators reject in environment variable names, so the
        // client -> tenant map may also be supplied as one JSON object in Conglomerate:OidcClientTenantsJson.
        builder.Services.PostConfigure<ConglomerateOptions>(options =>
        {
            var json = builder.Configuration["Conglomerate:OidcClientTenantsJson"];
            if (string.IsNullOrWhiteSpace(json)) return;
            var entries = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (entries is null) return;
            foreach (var (clientId, tenantKey) in entries)
                options.OidcClientTenants[clientId] = tenantKey;
        });
        builder.Services.AddIdentityApplication();
        builder.Services.AddOptions<His.Hope.IdentityService.Application.OpenShip.OpenShipConsoleOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Application.OpenShip.OpenShipConsoleOptions.SectionName));
        builder.Services.AddSingleton<His.Hope.IdentityService.Application.DevicePosture.DevicePosturePolicyEvaluator>();

        // Infrastructure access audit (Loki tenant openship-access-audit via the query relay).
        // Unconfigured hosts answer 503 infra_audit_unavailable instead of failing to start.
        builder.Services.AddOptions<His.Hope.IdentityService.Application.InfraAudit.InfraAuditOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Application.InfraAudit.InfraAuditOptions.SectionName));
        builder.Services.AddHttpClient(His.Hope.IdentityService.Api.InfraAudit.LokiInfraAuditLogReader.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(services => His.Hope.IdentityService.Api.InfraAudit.LokiInfraAuditLogReader.CreateHandler(
                services.GetRequiredService<Microsoft.Extensions.Options.IOptions<His.Hope.IdentityService.Application.InfraAudit.InfraAuditOptions>>().Value));
        builder.Services.AddSingleton<His.Hope.IdentityService.Api.InfraAudit.LokiInfraAuditLogReader>();
        builder.Services.AddSingleton<His.Hope.IdentityService.Application.InfraAudit.IInfraAuditLogReader>(services =>
            services.GetRequiredService<His.Hope.IdentityService.Api.InfraAudit.LokiInfraAuditLogReader>());
        builder.Services.AddSingleton<His.Hope.IdentityService.Application.InfraAudit.InfraAuditService>();
        // Security page: same relay, also tenant openship-runtime-security (Falco); acks in audit_logs.
        builder.Services.AddSingleton<His.Hope.IdentityService.Application.HostSecurity.ILokiStreamReader>(services =>
            services.GetRequiredService<His.Hope.IdentityService.Api.InfraAudit.LokiInfraAuditLogReader>());
        builder.Services.AddScoped<His.Hope.IdentityService.Application.HostSecurity.IHostSecurityAckStore,
            His.Hope.IdentityService.Api.HostSecurity.AuditLogHostSecurityAckStore>();
        builder.Services.AddScoped<His.Hope.IdentityService.Application.HostSecurity.HostSecurityService>();
        builder.Services.AddScoped<His.Hope.IdentityService.Api.HostSecurity.HostIntegrityApprovalStore>();
        // Zero Trust 3.5 R0: report-only sign-in risk score (events only, never blocks).
        His.Hope.IdentityService.Api.Risk.RiskScoringRegistration.AddSignInRiskScoring(builder.Services, builder.Configuration);

        // Agent root SSH grants: four-eyes approval, then Vault SSH CA signs the agent key.
        builder.Services.AddOptions<His.Hope.IdentityService.Application.InfraAccess.AgentRootOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Application.InfraAccess.AgentRootOptions.SectionName))
            .Validate(options => options.Validate().Count == 0,
                $"{His.Hope.IdentityService.Application.InfraAccess.AgentRootOptions.SectionName} is invalid (agent id, Vault mount/role, principal or duration bounds).")
            .ValidateOnStart();
        builder.Services.AddSingleton<His.Hope.IdentityService.Application.InfraAccess.IAgentRootCertificateSigner,
            VaultAgentRootCertificateSigner>();

        // Database access for people (openship docs/security/db-access-design.md, part A).
        builder.Services.AddOptions<His.Hope.IdentityService.Application.DbAccess.DbAccessOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Application.DbAccess.DbAccessOptions.SectionName))
            .Validate(options => Uri.TryCreate(options.GatewayUrl, UriKind.Absolute, out _) &&
                                 options.SessionTokenMinutes is >= 1 and <= 15 &&
                                 options.TokenAudience == "db-access",
                $"{His.Hope.IdentityService.Application.DbAccess.DbAccessOptions.SectionName} is invalid (gateway URL, token minutes 1-15, audience db-access).")
            .ValidateOnStart();
        builder.Services.AddSingleton<His.Hope.IdentityService.Api.DbAccess.DbAccessSessionTokenIssuer>();
        // 18.3: AI assistant, off by default until the Anthropic key is in Vault (DbAccess:Ai:Enabled).
        builder.Services.AddOptions<His.Hope.IdentityService.Application.DbAccess.DbAccessAiOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Application.DbAccess.DbAccessAiOptions.SectionName))
            .Validate(options => options.MaxRequestsPerHour is >= 1 and <= 1000 && !string.IsNullOrWhiteSpace(options.Model) &&
                                 !string.IsNullOrWhiteSpace(options.ApiKeyFile),
                $"{His.Hope.IdentityService.Application.DbAccess.DbAccessAiOptions.SectionName} is invalid (requests per hour 1-1000, model, API key file).")
            .ValidateOnStart();
        builder.Services.AddSingleton<His.Hope.IdentityService.Application.DbAccess.IDbAccessAiClient,
            His.Hope.IdentityService.Api.DbAccess.AnthropicDbAccessAiClient>();
        // 3.5/3.4: gateway risk events from Loki -> score -> step-up demand / auto-revoke.
        builder.Services.AddOptions<His.Hope.IdentityService.Application.DbAccess.DbAccessRiskOptions>()
            .Bind(builder.Configuration.GetSection(His.Hope.IdentityService.Application.DbAccess.DbAccessRiskOptions.SectionName))
            .Validate(options => options.StepUpScore is > 0 and <= 100 && options.RevokeScore >= options.StepUpScore &&
                                 options.RevokeScore <= 100 && !string.IsNullOrWhiteSpace(options.Tenant) &&
                                 !string.IsNullOrWhiteSpace(options.LogQl),
                $"{His.Hope.IdentityService.Application.DbAccess.DbAccessRiskOptions.SectionName} is invalid (scores 1-100, revoke >= step-up, tenant, LogQL).")
            .ValidateOnStart();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<His.Hope.IdentityService.Api.DbAccess.DbAccessRiskWorker>();
        builder.Services.AddHttpClient(His.Hope.IdentityService.Api.Endpoints.DbAccessConsoleEndpoints.HttpClientName, (services, client) =>
        {
            var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<His.Hope.IdentityService.Application.DbAccess.DbAccessOptions>>().CurrentValue;
            client.BaseAddress = new Uri(options.GatewayUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.GatewayTimeoutSeconds, 5, 120));
        });

        // LDAP Sync service (disabled by default)
        builder.Services.AddScoped<ExternalIdentityProviderRuntime>();
        builder.Services.AddScoped<LdapSyncService>();
        // Leaver paths outside the API layer (LDAP sync) end sessions through this.
        builder.Services.AddScoped<His.Hope.IdentityService.Application.Interfaces.IUserSessionRevoker, His.Hope.IdentityService.Api.Services.UserSessionRevoker>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<LdapBackgroundService>();
        builder.Services.AddOptions<IdentityRetentionOptions>()
            .Bind(builder.Configuration.GetSection("IdentityRetention"))
            .Validate(settings => settings.MaxRowsPerRun is > 0 and <= 100_000,
                "IdentityRetention:MaxRowsPerRun must be between 1 and 100000.")
            .Validate(settings => settings.BatchSize is > 0 and <= 10_000,
                "IdentityRetention:BatchSize must be between 1 and 10000.")
            .ValidateOnStart();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<IdentityRetentionWorker>();

        // gRPC services
        builder.Services.AddGrpc(options =>
        {
            options.EnableDetailedErrors = builder.Environment.IsDevelopment();
        });
        builder.Services.AddGrpcReflection();

        // Vault HTTP traffic uses the shared "vault" client registered by
        // AddHisHopeVault, which enforces the configured CA and client identity.
        // Separate clients here would bypass that mTLS configuration.
        builder.Services.AddSingleton<IVaultKeyProvider, VaultKeyService>();
        builder.Services.AddSingleton<VaultClientSecretStore>();

        // Health checks: Vault, DB, Redis — tagged for readiness probe
        builder.Services.AddSingleton<DbHealthCheck>(sp => new DbHealthCheck(
            builder.Configuration.GetConnectionString("IdentityDb")!,
            sp.GetRequiredService<His.Hope.Secrets.IVaultDatabaseConnectionStringResolver>()));
        builder.Services.AddHealthChecks()
            .AddCheck<VaultHealthCheck>("vault-transit", tags: new[] { "ready" })
            .AddCheck<DbHealthCheck>("identity-db", tags: new[] { "ready" })
            .AddCheck<RedisHealthCheck>("redis", tags: new[] { "ready" })
            // Degraded (never Unhealthy, never "ready") while security e-mail is not delivered.
            .AddCheck<His.Hope.IdentityService.Api.KnownDevices.IdentityEmailHealthCheck>("identity-email", tags: new[] { "email" });

        // Persist the DataProtection key ring in Redis so cookies, BFF session protection,
        // and MFA encryption survive container replacement and work across replicas.
        var dataProtectionRedis = builder.Configuration.GetConnectionString("Redis")
            ?? builder.Configuration.GetValue<string>(HisHopeConfigurationKeys.RedisConnectionString)
            ?? "localhost:6379";
        var dataProtectionKeyName = builder.Configuration[HisHopeConfigurationKeys.DataProtectionKeyName]
            ?? "HisHope:IdentityService:DataProtection:Keys";
        builder.Services.AddDataProtection()
            .SetApplicationName("His.Hope.IdentityService")
            .PersistKeysToStackExchangeRedis(
                RedisConnectionFactory.Connect(dataProtectionRedis, builder.Configuration),
                dataProtectionKeyName)
            // Reads Vault-transit-encrypted keys; encrypts new ones only with
            // DataProtection:KeyEncryption:Mode=VaultTransit (default Off).
            .UseHisHopeKeyEncryption(builder.Configuration);
        builder.Services.AddSingleton<AssurancePolicyService>(sp =>
            new AssurancePolicyService(AssurancePolicyService.LoadConfiguredPolicy(
                sp.GetRequiredService<IConfiguration>(),
                sp.GetRequiredService<IHostEnvironment>())));

        builder.Services.AddSingleton<SessionTokenProtector>();

        // MFA Secret Encryption: Vault transit (prod) or DataProtection (dev)
        var vaultTransitEnabled = builder.Configuration.GetValue("Vault:EnableTransit", builder.Environment.IsProduction());
        if (vaultTransitEnabled)
        {
            builder.Services.AddSingleton<IMfaSecretEncryptor, VaultMfaSecretEncryptor>();
        }
        else if (builder.Environment.IsProduction())
        {
            throw new InvalidOperationException("Vault:EnableTransit must be true in production for MFA secret encryption.");
        }
        else
        {
            builder.Services.AddSingleton<IMfaSecretEncryptor, AesMfaSecretEncryptor>();
        }

        builder.Services.AddSingleton<IDpopReplayCache>(sp =>
            new RedisDpopReplayCache(sp.GetRequiredService<IConnectionMultiplexer>()));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<DpopProofValidator>();
        builder.Services.AddScoped<OidcAuthorizeRequestReader>();

        // ─── OpenIddict OAuth2/OIDC Authorization Server ───
        var oidcConfig = builder.Configuration.GetSection("OpenIddict");
        var oidcSecurity = OidcSecurityConfiguration.Resolve(builder.Configuration, builder.Environment);

        builder.Services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore()
                       .UseDbContext<IdentityDbContext>();
            })
            .AddServer(options =>
            {
                options.SetIssuer(new Uri(oidcConfig["Issuer"]!));
                options.RegisterClaims("amr", "auth_time", "email", "email_verified",
                    His.Hope.IdentityService.Application.OpenShip.OpenShipConsoleClaims.Groups);

                options.SetAuthorizationEndpointUris(IdentityApiRoutes.OidcAuthorize);
                options.SetTokenEndpointUris(IdentityApiRoutes.OidcToken);
                options.SetEndSessionEndpointUris(IdentityApiRoutes.OidcLogout);
                options.SetRevocationEndpointUris(IdentityApiRoutes.OidcRevoke);
                options.SetIntrospectionEndpointUris(IdentityApiRoutes.OidcIntrospect);

                // OAuth 2.0 Pushed Authorization Requests (RFC 9126), Oidc:Par. Available but never
                // required globally: only clients in Oidc:Par:RequiredClients (or with the ft:par
                // requirement) must use it. OpenIddict authenticates confidential clients at
                // /connect/par like at /connect/token; public PKCE clients may push too.
                if (OidcPushedAuthorizationPolicy.IsEnabled(builder.Configuration))
                {
                    options.SetPushedAuthorizationEndpointUris(IdentityApiRoutes.OidcPushedAuthorization);
                    var requestUriLifetime = OidcPushedAuthorizationPolicy.ResolveRequestUriLifetime(builder.Configuration);
                    options.Configure(server => server.RequestTokenLifetime = requestUriLifetime);
                    options.RemoveEventHandler(OpenIddict.Server.OpenIddictServerHandlers.Authentication.ValidatePushedEndpointPermissions.Descriptor);
                    options.AddEventHandler(PushedAuthorizationEndpointPermissionHandler.Descriptor);
                    options.AddEventHandler(RequirePushedAuthorizationForListedClientsHandler.Descriptor);
                }

                options.AllowAuthorizationCodeFlow()
                       .AllowRefreshTokenFlow()
                       .AllowClientCredentialsFlow()
                       .AllowCustomFlow(AuthorizationConstants.GrantTypes.TokenExchange)
                       .RequireProofKeyForCodeExchange();

                // S256 only: with "plain" the challenge is the verifier itself, so an intercepted
                // authorization request would also reveal the verifier.
                options.Configure(server => server.CodeChallengeMethods.Remove(
                    OpenIddict.Abstractions.OpenIddictConstants.CodeChallengeMethods.Plain));

                // Keep refresh-token payloads server-side and make redeemed tokens
                // unusable immediately. The custom API refresh path additionally uses
                // Redis family reuse detection; OpenIddict owns /connect/token.
                options.UseReferenceRefreshTokens();
                options.SetRefreshTokenReuseLeeway(TimeSpan.Zero);

                // Register OIDC scopes used by SPA, dashboard, and admin apps
                options.RegisterScopes(
                    OpenIddictConstants.Scopes.OpenId,
                    OpenIddictConstants.Scopes.Profile,
                    OpenIddictConstants.Scopes.Email,
                    OpenIddictConstants.Scopes.Roles,
                    OpenIddictConstants.Scopes.OfflineAccess,
                    "hishop:permissions",
                    "hishop:admin",
                    "hishop:patients",
                    "hishop:appointments",
                    "hishop:clinical",
                    "hishop:lab",
                    "hishop:billing",
                    "hishop:pharmacy",
                    // Resource-specific scopes keep interoperability clients
                    // from turning a broad clinical permission into an
                    // unrestricted FHIR read surface.
                    "fhir.patient.read",
                    "fhir.encounter.read",
                    "platform.continuity.write",
                    // Workload scope for the OpenShip console-access lookup.
                    IdentityApiRoutes.OpenShipConsoleAccessScope,
                    // Workload scope for the agent root SSH certificate fetcher.
                    IdentityApiRoutes.OpenShipAgentRootCertificateScope,
                    // Workload scope for automated agent root grant revocation (Zero Trust 3.4).
                    IdentityApiRoutes.OpenShipAgentRootRevokeScope,
                    // Workload scope of db-access-gateway (grant status, column rules, statement audit).
                    IdentityApiRoutes.DbAccessGatewayScope,
                    // Workload scope for automated database access grant revocation (Zero Trust 3.4).
                    IdentityApiRoutes.OpenShipDbAccessRevokeScope);

                options.SetAccessTokenLifetime(TimeSpan.Parse(oidcConfig["AccessTokenLifetime"]!));
                options.SetRefreshTokenLifetime(TimeSpan.Parse(oidcConfig["RefreshTokenLifetime"]!));
                options.SetAuthorizationCodeLifetime(TimeSpan.Parse(oidcConfig["AuthorizationCodeLifetime"]!));

                if (oidcSecurity.SigningKey is not null)
                {
                    // OpenIddict signs with the first registered key. With the default
                    // RS256 preference the order is: active RSA key, additional RSA keys
                    // (published and accepted, not used to sign), then the optional ES256
                    // keys (published and accepted; they sign only for clients listed in
                    // Oidc:Signing:ClientAlgorithms, see ClientSigningAlgorithmHandler).
                    foreach (var signingKey in oidcSecurity.OrderedSigningKeys())
                        options.AddSigningKey(signingKey);
                }
                else
                {
                    // Development only. Production fails fast in OidcSecurityConfiguration.
                    options.AddEphemeralSigningKey();
                }

                if (oidcSecurity.EncryptionKey is not null)
                {
                    foreach (var encryptionKey in oidcSecurity.EncryptionKeys)
                        options.AddEncryptionKey(encryptionKey);
                }
                else
                {
                    // Development only. Production fails fast in OidcSecurityConfiguration.
                    options.AddEphemeralEncryptionKey();
                }

                var aspNetCore = options.UseAspNetCore();
                options.AddEventHandler(FixDiscoveryBaseUriHandler.Descriptor);
                options.AddEventHandler(DpopTokenBindingHandler.Descriptor);
                options.AddEventHandler(DpopTokenResponseHandler.Descriptor);
                options.AddEventHandler(CustomValidateAuthorizationRequest.Descriptor);
                options.AddEventHandler(CustomPopulateTokenClaims.Descriptor);
                options.AddEventHandler(CustomHandleClientCredentialsRequest.Descriptor);
                options.AddEventHandler(CustomHandleTokenExchangeRequest.Descriptor);
                // Both are no-ops until Oidc:Signing:ClientAlgorithms / Oidc:AccessTokenAudiences are set.
                options.AddEventHandler(ClientSigningAlgorithmHandler.Descriptor);
                options.AddEventHandler(AccessTokenAudienceRestrictionHandler.Descriptor);
                if (builder.Environment.IsDevelopment() || oidcConfig.GetValue<bool>("AllowInsecureHttp"))
                    aspNetCore.DisableTransportSecurityRequirement();

                aspNetCore.EnableAuthorizationEndpointPassthrough()
                           .EnableEndSessionEndpointPassthrough()
                           .EnableStatusCodePagesIntegration();
            })
            .AddValidation(options =>
            {
                // Keep API validation aligned with the public OIDC issuer used by the gateway.
                // UseLocalServer shares signing keys, while SetIssuer prevents the internal
                // container hostname from becoming the accepted token issuer.
                options.SetIssuer(new Uri(oidcConfig["Issuer"]!));
                options.UseLocalServer();
                options.UseAspNetCore();
            });

        // PHI Audit with durable background processing (HIPAA 164.312(b))
        // Audit events must not be discarded under load. A bounded queue applies
        // backpressure instead of allowing an outage to exhaust process memory.
        var auditCapacity = Math.Clamp(
            builder.Configuration.GetValue("Audit:ChannelCapacity", 10_000),
            100,
            1_000_000);
        var auditChannel = System.Threading.Channels.Channel.CreateBounded<His.Hope.Infrastructure.Audit.PhiAuditEntry>(
            new System.Threading.Channels.BoundedChannelOptions(auditCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
                FullMode = System.Threading.Channels.BoundedChannelFullMode.Wait
            });
        builder.Services.AddSingleton(auditChannel);

        var defaultAuditDescriptor = builder.Services.FirstOrDefault(
            sd => sd.ServiceType == typeof(His.Hope.Infrastructure.Audit.IAuditService));
        if (defaultAuditDescriptor != null)
            builder.Services.Remove(defaultAuditDescriptor);

        // Audit chain keys (Audit:Integrity). Mode defaults to Sha256: new rows keep the
        // legacy unkeyed link until Audit:Integrity:Mode=Hmac; configured keys are loaded
        // either way so the verifier can check HMAC rows. Misconfiguration fails at startup.
        builder.Services.AddSingleton<IAuditIntegrityKeyring>(
            AuditIntegrityKeyring.FromConfiguration(builder.Configuration));
        builder.Services.AddSingleton<DatabaseAuditService>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<DatabaseAuditBackgroundService>();
        // Audit:DeadLetter:ReplayMode: Legacy (default, the writer's own re-queue loop),
        // Worker (locked, idempotent replay below) or Off.
        if (!builder.Environment.IsEnvironment("Testing") &&
            AuditDeadLetterQueue.ResolveReplayMode(builder.Configuration[AuditDeadLetterQueue.ReplayModeKey]) == AuditDeadLetterReplayMode.Worker)
            builder.Services.AddHostedService<AuditDeadLetterReplayService>();
        if (!builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<AuditIntegrityVerifier>();

        builder.Services.AddSingleton<His.Hope.Infrastructure.Audit.IAuditService>(sp =>
        {
            var serilogAudit = new His.Hope.Infrastructure.Audit.AuditService();
            var dbAudit = sp.GetRequiredService<DatabaseAuditService>();
            return new CompositeAuditService(serilogAudit, dbAudit);
        });
        var defaultObservabilityAuditSink = builder.Services.FirstOrDefault(
            sd => sd.ServiceType == typeof(IAuditSink));
        if (defaultObservabilityAuditSink != null)
            builder.Services.Remove(defaultObservabilityAuditSink);
        builder.Services.AddSingleton<IdentityObservabilityAuditSink>();
        builder.Services.AddHisHopeExternalHttpClient(
            nameof(SiemWormAuditForwarder),
            "identity.siem");
        builder.Services.AddSingleton<SiemWormAuditForwarder>();
        builder.Services.AddSingleton<IAuditSink, IdentityDurableAuditSink>();

        if (!builder.Environment.IsEnvironment("Testing"))
        {
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Configure(builder.Configuration.GetSection("Kestrel"));
                options.Listen(System.Net.IPAddress.Any, 5003, listenOptions =>
                {
                    listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2;
                });
                options.Listen(System.Net.IPAddress.Any, 5007, listenOptions =>
                {
                    listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2;
                });
            });
        }
    }
}
