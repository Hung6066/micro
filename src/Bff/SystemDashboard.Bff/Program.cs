using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;
using His.Hope.Infrastructure;
using His.Hope.Infrastructure.Caching;
using His.Hope.Infrastructure.Security;
using His.Hope.Infrastructure.Security.Authorization;
using His.Hope.AspNetCore;
using His.Hope.Bff.Core.Authentication;
using His.Hope.Observability;
using His.Hope.Observability.OpenTelemetry;
using His.Hope.Resilience;
using His.Hope.ServiceDefaults;
using His.Hope.Configuration;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using SystemDashboard.Bff.Aggregators;
using SystemDashboard.Bff.Hubs;
using SystemDashboard.Bff.Middleware;
using SystemDashboard.Bff.Models;
using SystemDashboard.Bff.Services;

var builder = WebApplication.CreateBuilder(args);
var runtimeEndpoints = RuntimeConfigurationExtensions.BindServiceEndpoints(builder.Configuration, "SystemDashboard.Bff");

// The dashboard BFF is reached through a Kubernetes Service. Keep the
// container listener explicit so it is reachable from the dashboard nginx
// pod, not only through kubectl port-forward's local loopback path.
builder.WebHost.ConfigureKestrel(options => options.Listen(System.Net.IPAddress.Any, 5700));

builder.Services.AddHisHopeAspNetCore();
builder.Services.AddHisHopeRuntimeConfiguration(builder.Configuration, "SystemDashboard.Bff");
builder.Services.AddHisHopeServicePlugins(builder.Configuration);
builder.Services.AddObservability(options => options.ServiceName = "SystemDashboard.Bff");
builder.Services.AddHisHopeResilience(builder.Configuration);
var redis = RedisConnectionFactory.Connect(
    RuntimeConfigurationExtensions.ToRedisConnectionString(runtimeEndpoints.GetRequired("redis")),
    builder.Configuration);
builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
// Shared access-token revocation check (opt-in: Authentication:Revocation:Enabled) reads
// IdentityService's revocation keys through this Redis connection.
builder.Services.AddHisHopeTokenRevocationStore();
builder.Services.AddDataProtection()
    .SetApplicationName("His.Hope.IdentityService")
    .PersistKeysToStackExchangeRedis(
        redis,
        builder.Configuration[HisHopeConfigurationKeys.DataProtectionKeyName]
            ?? "HisHope:IdentityService:DataProtection:Keys")
    // Shared key ring: must read Vault-transit-encrypted keys written by any ring member.
    .UseHisHopeKeyEncryption(builder.Configuration);
builder.Services.AddSingleton<SessionTokenProtector>();

// Configuration
builder.Services.Configure<ConsulOptions>(builder.Configuration.GetSection(ConsulOptions.SectionName));
builder.Services.Configure<DockerOptions>(builder.Configuration.GetSection(DockerOptions.SectionName));
builder.Services.Configure<KubernetesOptions>(builder.Configuration.GetSection(KubernetesOptions.SectionName));
builder.Services.Configure<AlertManagerOptions>(builder.Configuration.GetSection(AlertManagerOptions.SectionName));
builder.Services.Configure<JaegerOptions>(builder.Configuration.GetSection(JaegerOptions.SectionName));
builder.Services.Configure<LokiOptions>(builder.Configuration.GetSection(LokiOptions.SectionName));

// JSON serialization
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

// Shared JWT/OIDC validation and authorization defaults.
His.Hope.AspNetCore.Authentication.JwtAuthenticationExtensions.AddHisHopeJwtAuthentication(builder.Services, builder.Configuration);
// Register the same permission catalog used by the domain services. Without
// this, policy-decorated BFF endpoints fail at runtime with a missing-policy
// exception instead of returning a fail-closed 401/403.
builder.Services.AddHisHopeAuthorization();

// CORS
builder.Services.AddCors(options =>
{
    var allowedOrigins = builder.Configuration
        .GetSection("Cors:AllowedOrigins")
        .Get<string[]>() ?? [];
    if (allowedOrigins.Length == 0)
        throw new InvalidOperationException("Cors:AllowedOrigins must contain at least one explicit origin.");

    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
            .WithHeaders("Accept", "Authorization", "Content-Type", "If-Match", "If-None-Match",
                HisHopeProtocolConstants.Headers.CorrelationId,
                HisHopeProtocolConstants.Headers.CsrfToken,
                HisHopeProtocolConstants.Headers.RequestedWith)
            .WithExposedHeaders(HisHopeProtocolConstants.Headers.EntityTag,
                HisHopeProtocolConstants.Headers.CorrelationId)
            .AllowCredentials();
    });
});

// Controllers
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

// SignalR
builder.Services.AddSignalR();

// Health checks
builder.Services.AddHealthChecks();

// Dashboard audit channel + background writer
builder.Services.AddSingleton(Channel.CreateUnbounded<AuditEvent>(
    new UnboundedChannelOptions { SingleReader = true }));
builder.Services.AddHostedService<AuditEventWriter>();

// Memory cache for aggregator responses
builder.Services.AddMemoryCache();

// Consul service discovery with retry + circuit breaker
builder.Services.AddHisHopeExternalHttpClient<IConsulDiscoveryService, ConsulDiscoveryService>("consul-discovery", client =>
{
    var consulAddress = builder.Configuration["Consul:Address"] ?? "http://localhost:8500";
    client.BaseAddress = new Uri(consulAddress);
    client.Timeout = TimeSpan.FromSeconds(10);
});

// Loki log querying with retry + circuit breaker
builder.Services.AddHisHopeExternalHttpClient<ILogQueryService, LokiQueryService>("loki", (sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<LokiOptions>>();
    client.BaseAddress = new Uri(options.Value.Url);
    client.Timeout = TimeSpan.FromSeconds(15);
});

// Prometheus metrics querying with retry + circuit breaker
builder.Services.AddHisHopeExternalHttpClient<IPrometheusQueryService, PrometheusQueryService>("prometheus", (sp, client) =>
{
    var endpoints = sp.GetRequiredService<ServiceEndpointOptions>();
    if (endpoints.TryGet("prometheus", out var prometheusUri))
    {
        client.BaseAddress = prometheusUri;
    }
    client.Timeout = TimeSpan.FromSeconds(15);
});

// Kubernetes Metrics API is the source of truth for pod CPU/memory in K3s.
// Prometheus remains the fallback used by Compose/VM deployments.
builder.Services.AddHisHopeExternalHttpClient<IKubernetesPodMetricsService, KubernetesPodMetricsService>("kubernetes.metrics", client =>
{
    // Use the cluster-local FQDN. Some CoreDNS configurations do not resolve
    // the shortened `kubernetes.default.svc` name from every pod search path.
    client.BaseAddress = new Uri("https://kubernetes.default.svc.cluster.local");
    client.Timeout = TimeSpan.FromSeconds(3);
})
.ConfigurePrimaryHttpMessageHandler(KubernetesApiHttpHandler.Create);

// Jaeger trace querying with retry + circuit breaker
builder.Services.AddHisHopeExternalHttpClient<IJaegerQueryService, JaegerQueryService>("jaeger", (sp, client) =>
{
    var jaegerOptions = sp.GetRequiredService<IOptions<JaegerOptions>>();
    client.BaseAddress = new Uri(jaegerOptions.Value.QueryUrl);
    client.Timeout = TimeSpan.FromSeconds(15);
});

// AlertManager alert querying with retry + circuit breaker
builder.Services.AddHisHopeExternalHttpClient<IAlertManagerService, AlertManagerService>("alertmanager", (sp, client) =>
{
    var amOptions = sp.GetRequiredService<IOptions<AlertManagerOptions>>();
    client.BaseAddress = new Uri(amOptions.Value.Url);
    client.Timeout = TimeSpan.FromSeconds(15);
});

// Logs aggregator
builder.Services.AddSingleton<ILogsAggregator, LogsAggregator>();

// Named HttpClient for direct health checks (fallback when Consul has no data)
builder.Services.AddHisHopeExternalHttpClient("health-check", "health-check", client =>
{
    client.Timeout = TimeSpan.FromSeconds(3);
});

builder.Services.AddHisHopeExternalHttpClient("elasticsearch-audit", "elasticsearch-audit", (sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<ElasticsearchOptions>>();
    client.BaseAddress = new Uri(options.Value.Url);
    client.Timeout = TimeSpan.FromSeconds(10);
});

// Resource aggregator
builder.Services.AddSingleton<IResourceAggregator, ResourceAggregator>();

// Metrics aggregator
builder.Services.AddSingleton<IMetricsAggregator, MetricsAggregator>();

// Traces aggregator
builder.Services.AddSingleton<ITracesAggregator, TracesAggregator>();

// Lifecycle services (Docker or Kubernetes based on config)
builder.Services.AddSingleton<DockerLifecycleService>();
builder.Services.AddSingleton<KubernetesLifecycleService>();
builder.Services.AddSingleton<DisabledLifecycleService>();
builder.Services.AddSingleton<IServiceLifecycleService>(sp =>
{
    var k8s = sp.GetRequiredService<IOptions<KubernetesOptions>>();
    if (k8s.Value.Enabled)
        return sp.GetRequiredService<KubernetesLifecycleService>();

    var docker = sp.GetRequiredService<IOptions<DockerOptions>>();
    return docker.Value.Enabled
        ? sp.GetRequiredService<DockerLifecycleService>()
        : sp.GetRequiredService<DisabledLifecycleService>();
});
builder.Services.AddSingleton<ILifecycleController, LifecycleController>();

// Background service: polls ES for new logs and pushes via SignalR
builder.Services.AddHostedService<LogStreamBackgroundService>();

// Background service: polls Prometheus every 2s and pushes metrics via SignalR
builder.Services.AddHostedService<MetricsBackgroundService>();

// Rate limiting
builder.Services.AddHisHopeRateLimiting(builder.Configuration);

// OpenTelemetry
builder.Services.AddHisHopeOpenTelemetryExporters(builder.Configuration, "SystemDashboard.Bff");

var app = builder.Build();

app.UseHisHopeAspNetCore();

// The three local apps share the Identity BFF session cookie.  The SPA
// auth interceptor always sends an Authorization header with the OIDC
// access token, but that token may carry an audience that does not match
// the BFF's JwtBearer configuration.  When the session cookie is present,
// inject the session JWT as the authenticated principal so that controller
// authorization works consistently across ports.
app.Use(async (context, next) =>
{
    if (context.Request.Cookies.TryGetValue(HisHopeProtocolConstants.Cookies.BrowserSession, out var sessionId) &&
        !string.IsNullOrWhiteSpace(sessionId))
    {
        var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
        var tokenProtector = context.RequestServices.GetRequiredService<SessionTokenProtector>();
        var sessionJson = await redis.GetDatabase().StringGetAsync($"session:{sessionId}");
        if (sessionJson.HasValue)
        {
            using var document = JsonDocument.Parse((string)sessionJson!);
            if (document.RootElement.TryGetProperty("Jwt", out var jwtElement) &&
                !string.IsNullOrWhiteSpace(jwtElement.GetString()))
            {
                string sessionJwt;
                try
                {
                    sessionJwt = tokenProtector.Unprotect(jwtElement.GetString()!);
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
                // Session exchange stores the same RSA/JWE access token used by
                // the other APIs. Forward it to the standard JWT middleware so
                // this BFF uses the shared key/issuer/audience validation instead
                // of the obsolete local HMAC session-key contract.
                context.Request.Headers.Authorization = $"Bearer {sessionJwt}";
            }
        }
    }

    await next();
});

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiting();
app.UseMiddleware<DashboardAuditMiddleware>();

// Liveness/readiness probes must remain reachable without a user session;
// protected dashboard data is exposed only through controller routes.
app.MapHisHopeHealthEndpoints();
app.MapControllers();
app.MapHub<LogStreamHub>("/ws/logshub").RequireAuthorization("Permission:dashboard.view");
app.MapHub<AlertHub>("/ws/alerthub").RequireAuthorization("Permission:dashboard.view");
app.MapHub<MetricsHub>("/ws/metricshub").RequireAuthorization("Permission:dashboard.view");

app.Run();

public partial class Program { }
