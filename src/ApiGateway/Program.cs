using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.RateLimiting;
using His.Hope.Infrastructure.Idempotency;
using His.Hope.Infrastructure.Middleware;
using His.Hope.Infrastructure.Qos;
using His.Hope.Infrastructure.Security;
using His.Hope.Infrastructure.Caching;
using His.Hope.Infrastructure.Configuration;
using His.Hope.AspNetCore;
using His.Hope.Observability;
using His.Hope.Observability.OpenTelemetry;
using Serilog;
using Serilog.Enrichers.Span;
using StackExchange.Redis;
using His.Hope.Bff.Core.Authentication;
using Microsoft.AspNetCore.DataProtection;
using His.Hope.Configuration;
using His.Hope.SharedKernel.Protocol;
using His.Hope.ServiceDefaults;
using His.Hope.ApiGateway;

His.Hope.Configuration.PlatformPki.Materialize();
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.ApplyOpenshipBindings(databaseConnectionName: null);
var runtimeEndpoints = RuntimeConfigurationExtensions.BindServiceEndpoints(builder.Configuration, "ApiGateway");
var identityTlsServerName = builder.Configuration["IDENTITY_TLS_SERVER_NAME"] ?? string.Empty;
var identityInternalEndpoint = runtimeEndpoints.GetRequired("identity-api");
var identityDestinationAddress = IdentityClusterHttpClientConfiguration.GetDestinationAddress(
    identityInternalEndpoint,
    identityTlsServerName);
var pluginRegistry = new ServicePluginRegistry(builder.Configuration);

builder.Services.AddHisHopeRuntimeConfiguration(builder.Configuration, "ApiGateway");
builder.Services.AddSingleton<IServicePluginRegistry>(pluginRegistry);

Uri? GetPluginEndpoint(string pluginKey, string endpointKey) =>
    (pluginRegistry.Get(pluginKey)?.Enabled ?? true)
        ? runtimeEndpoints.GetOptional(endpointKey)
        : null;

void AddOptionalCluster(Dictionary<string, string?> clusters, string pluginKey, string endpointKey, string clusterKey, string routePath)
{
    var endpoint = GetPluginEndpoint(pluginKey, endpointKey);
    if (endpoint is null)
    {
        clusters[$"ReverseProxy:Routes:{clusterKey}:Match:Path"] = "/__disabled__/{**catch-all}";
        return;
    }

    clusters[$"ReverseProxy:Clusters:{clusterKey}:Destinations:dest:Address"] = endpoint.ToString();
    clusters[$"ReverseProxy:Routes:{clusterKey}:ClusterId"] = clusterKey;
    clusters[$"ReverseProxy:Routes:{clusterKey}:Match:Path"] = routePath;
}

void DisableRoutesWhenEndpointMissing(
    Dictionary<string, string?> clusters,
    string pluginKey,
    string endpointKey,
    params string[] routeKeys)
{
    if (GetPluginEndpoint(pluginKey, endpointKey) is not null)
        return;

    foreach (var routeKey in routeKeys)
        clusters[$"ReverseProxy:Routes:{routeKey}:Match:Path"] = "/__disabled__/{**catch-all}";
}

var reverseProxyClusters = new Dictionary<string, string?>
{
    ["ReverseProxy:Clusters:identity:Destinations:dest:Address"] = identityDestinationAddress.ToString(),
};

// These BFFs are not part of the standalone manufacturing Compose stack. Add
// their proxy routes only when a deployment provides the corresponding
// SERVICE_* endpoint; the gateway must remain bootable without clinical apps.
AddOptionalCluster(reverseProxyClusters, "dashboard", "dashboard-bff", "dashboard-bff", "/api/v1/bff/dashboard/{**catch-all}");
AddOptionalCluster(reverseProxyClusters, "systemdashboard", "systemdashboard-bff", "systemdashboard-bff", "/api/v1/bff/system-dashboard/{**catch-all}");
AddOptionalCluster(reverseProxyClusters, "database-continuity", "database-continuity", "database-continuity", "/api/v1/admin/database-continuity/{**catch-all}");
DisableRoutesWhenEndpointMissing(reverseProxyClusters, "dashboard", "dashboard-bff", "dashboard-bff", "dashboard");
DisableRoutesWhenEndpointMissing(reverseProxyClusters, "systemdashboard", "systemdashboard-bff", "systemdashboard-bff");
DisableRoutesWhenEndpointMissing(reverseProxyClusters, "database-continuity", "database-continuity", "database-continuity");

AddOptionalCluster(reverseProxyClusters, "patient", "patient-api", "patients", "/api/v1/patients/{**catch-all}");
AddOptionalCluster(reverseProxyClusters, "appointment", "appointment-api", "appointments", "/api/v1/appointments/{**catch-all}");
AddOptionalCluster(reverseProxyClusters, "clinical", "clinical-api", "clinical", "/api/v1/encounters/{**catch-all}");
AddOptionalCluster(reverseProxyClusters, "lab", "lab-api", "lab", "/api/v1/lab-orders/{**catch-all}");
AddOptionalCluster(reverseProxyClusters, "billing", "billing-api", "billing", "/api/v1/invoices/{**catch-all}");
AddOptionalCluster(reverseProxyClusters, "pharmacy", "pharmacy-api", "pharmacy", "/api/v1/medications/{**catch-all}");

var pluginRouteKeys = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
{
    ["patient"] = ["patient-encounters", "patient-appointments", "patient-lab-orders", "patient-prescriptions", "patient-invoices"],
    ["appointment"] = ["appointments", "patient-appointments"],
    ["clinical"] = ["patient-encounters"],
    ["lab"] = ["patient-lab-orders", "lab-orders", "lab-critical-alerts-hub-root", "lab-critical-alerts-hub", "lab-critical-alerts", "lab-critical-alert-rules"],
    ["billing"] = ["patient-invoices"],
    ["pharmacy"] = ["patient-prescriptions", "pharmacy-prescriptions"],
    ["manufacturing"] = ["manufacturing"],
    ["commerce"] = ["commerce"],
    ["content"] = ["content"]
};

foreach (var (pluginKey, routeKeys) in pluginRouteKeys)
{
    var endpointKey = pluginKey switch
    {
        "patient" => "patient-api",
        "appointment" => "appointment-api",
        "clinical" => "clinical-api",
        "lab" => "lab-api",
        "billing" => "billing-api",
        "pharmacy" => "pharmacy-api",
        "manufacturing" => "manufacturing",
        "commerce" => "commerce",
        "content" => "content",
        _ => pluginKey
    };

    if (GetPluginEndpoint(pluginKey, endpointKey) is not null)
        continue;

    foreach (var routeKey in routeKeys)
        reverseProxyClusters[$"ReverseProxy:Routes:{routeKey}:Match:Path"] = "/__disabled__/{**catch-all}";
}

// Manufacturing is an optional vertical slice during the rollout. Keep the
// gateway bootable in environments that have not deployed it yet, while
// enabling the buyer app route whenever SERVICE_MANUFACTURING_URL is present.
var manufacturingEndpoint = runtimeEndpoints.GetOptional("manufacturing");
if (manufacturingEndpoint is not null && (pluginRegistry.Get("manufacturing")?.Enabled ?? true))
{
    reverseProxyClusters["ReverseProxy:Clusters:manufacturing:Destinations:dest:Address"] = manufacturingEndpoint.ToString();
    reverseProxyClusters["ReverseProxy:Routes:manufacturing:ClusterId"] = "manufacturing";
    reverseProxyClusters["ReverseProxy:Routes:manufacturing:Match:Path"] = "/api/v1/manufacturing/{**catch-all}";
}

var commerceEndpoint = runtimeEndpoints.GetOptional("commerce");
if (commerceEndpoint is not null && (pluginRegistry.Get("commerce")?.Enabled ?? true))
{
    reverseProxyClusters["ReverseProxy:Clusters:commerce:Destinations:dest:Address"] = commerceEndpoint.ToString();
    reverseProxyClusters["ReverseProxy:Routes:commerce:ClusterId"] = "commerce";
    reverseProxyClusters["ReverseProxy:Routes:commerce:Match:Path"] = "/api/v1/commerce/{**catch-all}";
}

var contentEndpoint = runtimeEndpoints.GetOptional("content");
if (contentEndpoint is not null && (pluginRegistry.Get("content")?.Enabled ?? true))
{
    reverseProxyClusters["ReverseProxy:Clusters:content:Destinations:dest:Address"] = contentEndpoint.ToString();
    reverseProxyClusters["ReverseProxy:Routes:content:ClusterId"] = "content";
    reverseProxyClusters["ReverseProxy:Routes:content:Match:Path"] = "/api/v1/content/{**catch-all}";
}
builder.Configuration.AddInMemoryCollection(reverseProxyClusters);
builder.Services.AddHisHopeAspNetCore();
builder.Services.AddObservability(options => options.ServiceName = "ApiGateway");
builder.Services.AddHisHopeOpenTelemetryExporters(builder.Configuration, "ApiGateway");

builder.Host.UseSerilog((context, config) =>
    config.ReadFrom.Configuration(context.Configuration).Enrich.WithSpan());

// SECURITY: CORS configured with explicit allowed origins from configuration.
// CORS uses explicit configured origins and never falls back to a wildcard.
// with credentials. Methods and headers are explicitly allowlisted.
var allowedOrigins = (builder.Configuration.GetValue<string>(HisHopeConfigurationKeys.CorsAllowedOrigins, "") ?? string.Empty)
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length == 0)
            throw new InvalidOperationException($"{HisHopeConfigurationKeys.CorsAllowedOrigins} must contain at least one explicit origin.");

        // SECURITY: only configured origins are allowed. Never fall back to a wildcard.
        policy.WithOrigins(allowedOrigins)
              .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
              .WithHeaders("Accept", "Authorization", "DPoP", "Content-Type", "If-Match", "If-None-Match",
                  HisHopeProtocolConstants.Headers.CorrelationId,
                  HisHopeProtocolConstants.Headers.CsrfToken,
                  HisHopeProtocolConstants.Headers.RequestedWith,
                  HisHopeProtocolConstants.Headers.Timezone,
                  HisHopeProtocolConstants.Headers.Currency,
                  // Manufacturing electronic signatures (plan 2.1): the reason in, the signature id out.
                  "X-Signature-Reason")
              .WithExposedHeaders(HisHopeProtocolConstants.Headers.Authorization,
                  HisHopeProtocolConstants.Headers.EntityTag,
                  HisHopeProtocolConstants.Headers.CorrelationId,
                  "X-Signature-Id")
              .AllowCredentials();
    });
});

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddTransforms<DpopHeaderTransform>()
    .ConfigureHttpClient((context, handler) =>
    {
        IdentityClusterHttpClientConfiguration.Configure(
            context.ClusterId,
            handler,
            identityInternalEndpoint,
            identityTlsServerName);

        // Recycle connections every 2 minutes to prevent stale connections
        // across container restarts, while still benefiting from pooling.
        handler.PooledConnectionLifetime = TimeSpan.FromMinutes(2);
        handler.MaxConnectionsPerServer = 20;
    });

// BFF session bridge: keep access tokens server-side in Redis and attach the
// current session JWT only to internal downstream proxy requests.
var redisConnection = RuntimeConfigurationExtensions.ToRedisConnectionString(
    runtimeEndpoints.GetRequired("redis"));
var redis = RedisConnectionFactory.Connect(redisConnection, builder.Configuration);
builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
// Sessions and the session-token key ring belong to IdentityService. With a per-service Redis
// prefix (Openship) they live under IdentityService's prefix, so read them there; otherwise the
// gateway would find no session, attach no bearer and every downstream API would answer 401.
var identitySessionRedis = new IdentitySessionRedis(redis, IdentitySessionRedis.ReadPrefix(builder.Configuration));
builder.Services.AddSingleton(identitySessionRedis);
var dataProtectionKeyRing = builder.Configuration[HisHopeConfigurationKeys.DataProtectionKeyName]
    ?? "HisHope:IdentityService:DataProtection:Keys";
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("His.Hope.IdentityService");
if (identitySessionRedis.IdentityKeyPrefix is null)
{
    dataProtection.PersistKeysToStackExchangeRedis(redis, dataProtectionKeyRing);
}
else
{
    // Read-only consumer of IdentityService's ring: IdentityService generates and rotates keys.
    builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(options =>
        options.XmlRepository = identitySessionRedis.CreateKeyRingRepository(dataProtectionKeyRing));
    dataProtection.DisableAutomaticKeyGeneration();
}
// Shared key ring: must read Vault-transit-encrypted keys written by any ring member.
dataProtection.UseHisHopeKeyEncryption(builder.Configuration);
builder.Services.AddSingleton<SessionTokenProtector>();
builder.Services.AddSingleton(SessionTokenDecryptor.FromConfiguration(builder.Configuration));

builder.Services.AddGrpc();
builder.Services.AddHealthChecks();

// === QoS: 5-tier request priority admission control ===
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var options = new PriorityAdmissionOptions();
    config.GetSection("PriorityAdmission").Bind(options);
    return options;
});

// === Idempotency: safe retries for POST/PUT/PATCH requests ===
builder.Services.AddIdempotency(builder.Configuration);

// === Rate limiting per IP + per user for the gateway ===
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                // Keep the gateway limiter configurable. A single admin/IAM
                // route loads several read endpoints in parallel; the old
                // hard-coded 100 requests/minute caused legitimate navigation
                // to receive 429s and made the UI appear intermittently down.
                // Authentication endpoints retain their stricter named policy.
                PermitLimit = builder.Configuration.GetValue("RateLimiting:MaxRequestsPerIp", 1000),
                Window = TimeSpan.FromMinutes(builder.Configuration.GetValue("RateLimiting:WindowMinutes", 1)),
                QueueLimit = builder.Configuration.GetValue("RateLimiting:QueueLimit", 25),
            }));
});

var requireGatewayHttps = builder.Configuration.GetValue(HisHopeConfigurationKeys.Gateway.RequireHttps, false);
var gatewayCertificate = requireGatewayHttps
    ? LoadCertificate(builder.Configuration)
    : null;

builder.WebHost.ConfigureKestrel(options =>
{
    var env = builder.Environment;
    if (env.IsDevelopment())
    {
        // Development: HTTP only on port 5000
        options.ListenAnyIP(5000, listenOptions =>
        {
            listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2;
        });
    }
    else
    {
        // Production can terminate TLS at the edge (the default) or at the
        // gateway when Gateway:RequireHttps=true. Never silently claim HTTPS
        // while binding a plaintext socket.
        options.ListenAnyIP(5000, listenOptions =>
        {
            listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2;
            if (gatewayCertificate is not null)
                listenOptions.UseHttps(gatewayCertificate);
        });
        options.ListenAnyIP(5011, listenOptions =>
        {
            listenOptions.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2;
        });
    }
});

var app = builder.Build();

app.UseHisHopeAspNetCore();

app.UseSecurityHeaders();
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/Account"))
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["Content-Security-Policy"] =
                "default-src 'self'; " +
                "base-uri 'self'; " +
                "object-src 'none'; " +
                "frame-ancestors 'none'; " +
                "form-action 'self'; " +
                "script-src 'self'; " +
                "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
                "font-src 'self' https://fonts.gstatic.com; " +
                "img-src 'self' data:; " +
                "connect-src 'self' http://localhost:5000 http://localhost:8081 http://localhost:8082 http://localhost:8083";
            return Task.CompletedTask;
        });
    }

    await next();
});
app.UseCors();  // Must be after UseSecurityHeaders, before UseRateLimiter
app.UseRateLimiter();
app.UseSerilogRequestLogging();

// YARP forwards OIDC responses from the container network. Rewrite absolute
// IdentityService redirects to the public gateway origin before they reach a
// browser; Docker hostnames must never be exposed to SPA clients.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/connect") ||
        context.Request.Path.StartsWithSegments("/Account"))
    {
        context.Response.OnStarting(() =>
        {
            if (context.Response.Headers.TryGetValue("Location", out var location))
            {
                var publicOrigin = $"{context.Request.Scheme}://{context.Request.Host}".TrimEnd('/');
                context.Response.Headers.Location = location.ToString()
                    .Replace("http://identityservice:5003", publicOrigin, StringComparison.OrdinalIgnoreCase)
                    .Replace("http://identityservice:5001", publicOrigin, StringComparison.OrdinalIgnoreCase)
                    .Replace("http://identityservice:5000", publicOrigin, StringComparison.OrdinalIgnoreCase)
                    // OpenIddict uses its configured issuer when creating the
                    // login redirect. Keep the host selected by the caller so
                    // native clients do not receive a localhost or Docker URL.
                    .Replace("http://localhost:5001", publicOrigin, StringComparison.OrdinalIgnoreCase)
                    .Replace("http://localhost:5000", publicOrigin, StringComparison.OrdinalIgnoreCase);
            }

            return Task.CompletedTask;
        });
    }

    await next();
});

// QoS: Resolve X-Priority header (P0–P4, default P1) and store in HttpContext.Items
app.UsePriorityHeader();

// QoS: Admission control — shed low-priority requests when service is at capacity
app.UsePriorityAdmission();

app.UseIdempotency();

app.Use(async (context, next) =>
{
    var cookieBackedIdentityRoute =
        // OIDC and server-rendered account endpoints must authenticate with
        // the Identity application cookie. Injecting the BFF HMAC session JWT
        // here makes Identity select JWT validation and breaks /connect/authorize.
        context.Request.Path.StartsWithSegments("/connect") ||
        context.Request.Path.StartsWithSegments("/Account") ||
        context.Request.Path.StartsWithSegments("/api/v1/auth") ||
        // Database continuity has its own shared-session bridge and policy
        // boundary. Let it unprotect hishop_sid locally instead of receiving
        // the gateway's generic bearer projection.
        context.Request.Path.StartsWithSegments("/api/v1/admin/database-continuity");
    var continuityRoute = context.Request.Path.StartsWithSegments("/api/v1/admin/database-continuity");

    var hasSessionCookie = context.Request.Cookies.TryGetValue(HisHopeProtocolConstants.Cookies.BrowserSession, out var sessionId) &&
        !string.IsNullOrWhiteSpace(sessionId);

    // Identity's policy scheme intentionally selects its browser cookie when
    // no bearer is present. Do not replace that cookie flow with the session
    // JWT on admin/settings/audit/auth endpoints; those endpoints validate
    // OIDC bearer tokens or the Identity application cookie.
    if (hasSessionCookie &&
        (!cookieBackedIdentityRoute || continuityRoute) &&
        (!context.Request.Headers.ContainsKey("Authorization") || continuityRoute))
    {
        var sessions = context.RequestServices.GetRequiredService<IdentitySessionRedis>();
        var tokenProtector = context.RequestServices.GetRequiredService<SessionTokenProtector>();
        var sessionLogger = context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("His.Hope.ApiGateway.SessionBridge");
        var sessionJson = await sessions.GetSessionJsonAsync(sessionId!, sessionLogger);
        if (sessionJson is not null)
        {
            try
            {
                using var document = JsonDocument.Parse(sessionJson);
                if (document.RootElement.TryGetProperty("Jwt", out var jwtElement))
                {
                    var protectedJwt = jwtElement.GetString();
                    if (!string.IsNullOrWhiteSpace(protectedJwt))
                    {
                        if (continuityRoute)
                        {
                            // Keep the protected session token opaque at the
                            // gateway boundary. The continuity service owns
                            // the same DataProtection key ring and unwraps
                            // X-HisHope-Session-Token immediately before JWT
                            // authentication. Unprotecting here first made a
                            // transient key-ring mismatch degrade to an empty
                            // Authorization header and an unexplained 401.
                            context.Request.Headers.Remove("Authorization");
                            context.Request.Headers["X-HisHope-Session-Token"] = protectedJwt;
                            await next();
                            return;
                        }
                        var jwt = tokenProtector.Unprotect(protectedJwt);
                        // Services cannot decrypt Identity's encrypted session token; forward
                        // its inner signed JWT instead (see SessionTokenDecryptor).
                        var bearer = context.RequestServices.GetRequiredService<SessionTokenDecryptor>()
                            .ToForwardedBearer(jwt);
                        context.Request.Headers.Authorization = $"Bearer {bearer}";
                        // Mark the internal BFF session token so IdentityService
                        // selects its RSA/JWE validator instead of treating it
                        // as an OpenIddict access token.
                        context.Request.Headers["X-HisHope-Session"] = "1";
                    }
                }
            }
            catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or RedisException
                or Microsoft.IdentityModel.Tokens.SecurityTokenException or ArgumentException)
            {
                // Never forward plaintext or invalid session tokens. Log it: a silent failure here
                // shows up downstream only as an unexplained 401 (key ring mismatch or unreadable ring).
                sessionLogger.LogWarning("Browser session token could not be unprotected ({Reason}); request forwarded without a bearer.",
                    exception.Message);
            }
        }
    }

    await next();
});

// Cookie-authenticated browser mutations must present the synchronizer token.
// The session exchange is exempt because it creates the CSRF cookie.
app.Use(async (context, next) =>
{
    if (context.Request.Method is "POST" or "PUT" or "PATCH" or "DELETE"
        && context.Request.Path.StartsWithSegments("/api")
        && !context.Request.Path.StartsWithSegments("/api/v1/auth/session/exchange")
        // Preserve logout for sessions issued before the CSRF cookie rollout.
        && !context.Request.Path.StartsWithSegments("/api/v1/auth/logout"))
    {
        var sessionId = context.Request.Cookies[HisHopeProtocolConstants.Cookies.BrowserSession];
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            var csrfCookie = context.Request.Cookies["hishop_csrf"];
            var csrfHeader = context.Request.Headers["X-CSRF-Token"].FirstOrDefault();
            var sessions = context.RequestServices.GetRequiredService<IdentitySessionRedis>();
            var sessionJson = await sessions.GetSessionJsonAsync(sessionId,
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("His.Hope.ApiGateway.SessionBridge"));
            var valid = false;
            if (sessionJson is not null && !string.IsNullOrWhiteSpace(csrfCookie) && !string.IsNullOrWhiteSpace(csrfHeader))
            {
                try
                {
                    using var document = JsonDocument.Parse(sessionJson);
                    var expected = document.RootElement.TryGetProperty("CsrfToken", out var csrf)
                        ? csrf.GetString()
                        : null;
                    valid = !string.IsNullOrWhiteSpace(expected)
                        && CryptographicOperations.FixedTimeEquals(
                            System.Text.Encoding.UTF8.GetBytes(expected),
                            System.Text.Encoding.UTF8.GetBytes(csrfCookie))
                        && CryptographicOperations.FixedTimeEquals(
                            System.Text.Encoding.UTF8.GetBytes(expected),
                            System.Text.Encoding.UTF8.GetBytes(csrfHeader));
                }
                catch (JsonException) { }
            }

            if (!valid)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }
    }

    await next();
});

// Preserve the public origin for downstream DPoP proof validation. YARP does
// not guarantee these headers for every configured route, so set them from
// the already-routed gateway request and never trust client-supplied values.
app.Use(async (context, next) =>
{
    context.Request.Headers["X-Forwarded-Proto"] = context.Request.Scheme;
    context.Request.Headers["X-Forwarded-Host"] = context.Request.Host.Value;
    await next();
});

// This probe used to be exposed anonymously and disclosed internal service
// health/status through the public gateway. Keep it available only when an
// operator explicitly opts in for local development; it is absent by default
// in production and cannot become an accidental information oracle.
if (builder.Environment.IsDevelopment() &&
    builder.Configuration.GetValue("Diagnostics:EnablePatientProbe", false))
{
    app.MapGet("/diag/patients", async (HttpContext ctx) =>
    {
        var patientEndpoint = GetPluginEndpoint("patient", "patient-api");
        if (patientEndpoint is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await ctx.Response.WriteAsync("Patient plugin is disabled or unavailable.");
            return;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var resp = await http.GetAsync(new Uri(
                patientEndpoint,
                "api/v1/patients/search?q=&page=1&pageSize=1"));
            sw.Stop();
            await ctx.Response.WriteAsync($"OK: {resp.StatusCode} in {sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            sw.Stop();
            await ctx.Response.WriteAsync($"FAIL: {ex.GetType().Name}: {ex.Message} after {sw.ElapsedMilliseconds}ms");
        }
    });
}

// Shared proxy helper — bypasses YARP HttpForwarder connection pool issues
// that cause 60s timeouts when proxying to backend services.
// Direct HttpClient works instantly (14ms vs 60000ms through YARP).
var proxyHandler = new System.Net.Http.SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    MaxConnectionsPerServer = 20,
    ConnectTimeout = TimeSpan.FromSeconds(5),
};
var proxyClient = new HttpClient(proxyHandler)
{
    Timeout = TimeSpan.FromSeconds(25),
};

void MapDirectProxy(
    string pathPrefix,
    Uri serviceBaseAddress,
    Func<HttpContext, bool>? additionalMatch = null)
{
    app.Use(async (ctx, next) =>
    {
        if (!ctx.Request.Path.StartsWithSegments(pathPrefix) ||
            (additionalMatch is not null && !additionalMatch(ctx)))
        {
            await next();
            return;
        }

        var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("DirectProxy");
        logger.LogInformation("DirectProxy MATCH: path={Path} -> {BaseAddress}", ctx.Request.Path, serviceBaseAddress);

        var catchAll = ctx.Request.Path.Value![pathPrefix.Length..];
        var targetUrl = new Uri(serviceBaseAddress, $"{pathPrefix.TrimStart('/')}{catchAll}{ctx.Request.QueryString}");
        using var request = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), targetUrl);

        if (ctx.Request.ContentLength > 0)
        {
            request.Content = new StreamContent(ctx.Request.Body);
            if (ctx.Request.Headers.TryGetValue("Content-Type", out var ct))
                request.Content.Headers.TryAddWithoutValidation("Content-Type", ct.ToArray());
        }

        // Preserve sender-constrained authentication and the public origin
        // used by downstream DPoP htu validation. The direct proxy path must
        // carry the same security headers as the YARP path.
        ctx.Request.Headers["X-Forwarded-Proto"] = ctx.Request.Scheme;
        ctx.Request.Headers["X-Forwarded-Host"] = ctx.Request.Host.Value;
        foreach (var h in ctx.Request.Headers)
        {
            if (h.Key is "Authorization" or "DPoP" or "X-Forwarded-Proto" or "X-Forwarded-Host" or "X-HisHope-Session" or "Accept" or "Accept-Language"
                or HisHopeProtocolConstants.Headers.CorrelationId
                or HisHopeProtocolConstants.Headers.Timezone
                or HisHopeProtocolConstants.Headers.Currency
                or HisHopeProtocolConstants.Headers.ContentType)
                try { request.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray()); } catch { }
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            using var resp = await proxyClient.SendAsync(request, cts.Token);
            logger.LogInformation("DirectProxy RESP: status={Status} contentType={CT} contentLen={Len}",
                (int)resp.StatusCode, resp.Content.Headers.ContentType, resp.Content.Headers.ContentLength);
            ctx.Response.StatusCode = (int)resp.StatusCode;
            foreach (var h in resp.Headers)
            {
                if (h.Key is not ("Connection" or "Keep-Alive" or "Proxy-Authenticate" or
                    "Proxy-Authorization" or "TE" or "Trailer" or "Transfer-Encoding" or "Upgrade"))
                    ctx.Response.Headers[h.Key] = h.Value.ToArray();
            }

            foreach (var h in resp.Content.Headers)
            {
                if (h.Key is "Content-Length" or "Transfer-Encoding")
                    continue;

                ctx.Response.Headers[h.Key] = h.Value.ToArray();
            }

            if (resp.Content.Headers.ContentLength is long contentLength)
                ctx.Response.ContentLength = contentLength;

            await resp.Content.CopyToAsync(ctx.Response.Body, cts.Token);
            logger.LogInformation("DirectProxy DONE: path={Path}", ctx.Request.Path);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation("DirectProxy CANCELED by client: path={Path}", ctx.Request.Path);
            if (!ctx.Response.HasStarted)
                ctx.Response.StatusCode = 499;
        }
        catch (OperationCanceledException ex)
        {
            logger.LogError(ex, "DirectProxy TIMEOUT: path={Path}", ctx.Request.Path);
            if (!ctx.Response.HasStarted)
            {
                ctx.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
                await ctx.Response.WriteAsync("Proxy upstream timeout");
            }
        }
        catch (Exception ex)
        {
            ctx.Response.StatusCode = 502;
            await ctx.Response.WriteAsync($"Proxy error: {ex.GetType().Name}: {ex.Message}");
        }
    });
}

void MapOptionalDirectProxy(
    string pluginKey,
    string endpointKey,
    string pathPrefix,
    Func<HttpContext, bool>? additionalMatch = null)
{
    var endpoint = GetPluginEndpoint(pluginKey, endpointKey);
    if (endpoint is not null)
        MapDirectProxy(pathPrefix, endpoint, additionalMatch);
}

static bool MatchesPatientAggregate(HttpContext ctx, string resource)
{
    var segments = ctx.Request.Path.Value?
        .Split('/', StringSplitOptions.RemoveEmptyEntries);

    return segments is { Length: 5 } &&
        segments[0].Equals("api", StringComparison.OrdinalIgnoreCase) &&
        segments[1].Equals("v1", StringComparison.OrdinalIgnoreCase) &&
        segments[2].Equals("patients", StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParse(segments[3], out _) &&
        segments[4].Equals(resource, StringComparison.OrdinalIgnoreCase);
}

// Patient aggregate routes must be registered before the broad patient proxy;
// otherwise /api/v1/patients/{id}/... is incorrectly sent to PatientService.
MapOptionalDirectProxy("clinical", "clinical-api", "/api/v1/patients",
    ctx => MatchesPatientAggregate(ctx, "encounters"));
MapOptionalDirectProxy("appointment", "appointment-api", "/api/v1/patients",
    ctx => MatchesPatientAggregate(ctx, "appointments"));
MapOptionalDirectProxy("lab", "lab-api", "/api/v1/patients",
    ctx => MatchesPatientAggregate(ctx, "lab-orders"));
MapOptionalDirectProxy("pharmacy", "pharmacy-api", "/api/v1/patients",
    ctx => MatchesPatientAggregate(ctx, "prescriptions"));
MapOptionalDirectProxy("billing", "billing-api", "/api/v1/patients",
    ctx => MatchesPatientAggregate(ctx, "invoices"));

MapOptionalDirectProxy("patient", "patient-api", "/api/v1/patients");
MapOptionalDirectProxy("clinical", "clinical-api", "/api/v1/encounters");
MapOptionalDirectProxy("pharmacy", "pharmacy-api", "/api/v1/medications");
MapOptionalDirectProxy("lab", "lab-api", "/api/v1/lab-orders");
MapOptionalDirectProxy("billing", "billing-api", "/api/v1/invoices");

app.MapReverseProxy();

app.MapGet("/", () => Results.Ok(new
{
    service = "His.Hope API Gateway",
    version = "1.0.0",
    status = "running",
    endpoints = new[] { "/api/v1/auth", "/api/v1/patients", "/api/v1/appointments", "/api/v1/encounters", "/api/v1/invoices", "/api/v1/lab-orders", "/api/v1/medications", "/api/v1/prescriptions" }
}));

app.MapHisHopeHealthEndpoints();

app.Run();

static X509Certificate2 LoadCertificate(IConfiguration config)
{
    var certPath = config[HisHopeConfigurationKeys.Certificates.Path];
    var certPassword = config[HisHopeConfigurationKeys.Certificates.Password];
    if (!string.IsNullOrEmpty(certPath) && !string.IsNullOrEmpty(certPassword))
        return new X509Certificate2(certPath, certPassword);
    var pfxPath = Path.Combine(AppContext.BaseDirectory, "Certificates", "server.pfx");
    if (File.Exists(pfxPath))
        throw new InvalidOperationException(
            "Gateway TLS certificate exists but its password was not supplied by the runtime secret provider.");
    throw new InvalidOperationException(
        "Gateway:RequireHttps is enabled but no configured gateway certificate was found.");
}
