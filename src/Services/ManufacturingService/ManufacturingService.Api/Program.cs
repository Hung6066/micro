using His.Hope.AspNetCore.Authentication;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.ServiceDefaults;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using His.Hope.Authorization;
using His.Hope.Infrastructure.Security;
using His.Hope.Infrastructure.Middleware;
using His.Hope.Infrastructure.Configuration;
using His.Hope.Configuration;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using His.Hope.Observability.OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

His.Hope.Configuration.PlatformPki.Materialize();
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.ApplyOpenshipBindings("ManufacturingDb");

builder.Services.AddHisHopeTenantPlacement(builder.Configuration);
builder.Services.AddManufacturingInfrastructure(builder.Configuration);
// Plan 3.3: readiness fails while the database is unreachable; liveness has no external
// dependency (no "live" check), so a database outage takes the pod out of the Service without
// restarting it. RabbitMQ is not a readiness dependency: the consumers and the outbox dispatcher
// reconnect on their own, and their state is in /metrics (manufacturing_consumer_connected,
// manufacturing_outbox_messages).
builder.Services.AddHealthChecks()
    .AddCheck<ManufacturingDatabaseHealthCheck>(
        "manufacturing-db",
        tags: ["ready"],
        timeout: TimeSpan.FromSeconds(5));
builder.Services.AddHisHopeServicePlatform(builder.Configuration, "manufacturing-service");
// Plan 3.2: the service's own meter on the shared Prometheus exporter, and EF Core spans
// (without SQL text, as in the shared instrumentation) on the shared tracer.
builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter(ManufacturingMetrics.MeterName));
builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing
    .AddEntityFrameworkCoreInstrumentation(options => options.SetDbStatementForText = false));

builder.Services.AddHisHopeRedisDataProtection(
    builder.Configuration,
    builder.Environment,
    "His.Hope.ManufacturingService",
    "HisHope:ManufacturingService:DataProtection:Keys");

His.Hope.AspNetCore.Authentication.JwtAuthenticationExtensions.AddHisHopeJwtAuthentication(
    builder.Services,
    builder.Configuration);
builder.Services.AddHisHopeDpopValidation();
builder.Services.AddHisHopeAuthorization();

var app = builder.Build();

app.UseGlobalExceptionHandler();
// GET /metrics on the service port, before authentication and tenant resolution: Prometheus
// scrapes it inside the cluster (docker/prometheus.manufacturing.yml). The API gateway only
// proxies /api/v1/manufacturing/**, so it is not reachable from outside.
app.UseHisHopePrometheusEndpoint();
app.UseHisHopeServiceDefaults();
app.UseDpopAuthorizationSchemeNormalization();
app.UseAuthentication();
app.UseDpopAccessTokenValidation();
app.UseAuthorization();
app.UseHisHopeTenantScope();
app.UseMiddleware<TenantRequestNormalizationMiddleware>();

app.ValidateHisHopeTenantPlacement();
var runManufacturingMigrations = PersistenceMigrationStartupPolicy.ShouldRunMigrations(
    builder.Configuration,
    app.Environment,
    "ManufacturingService");
if (runManufacturingMigrations)
{
    await app.Services.MigrateManufacturingDatabaseAsync(
        initializeApplicationStores: !builder.Configuration.GetValue("Persistence:MigrationOnly", false),
        cancellationToken: app.Lifetime.ApplicationStopping);
}

if (builder.Configuration.GetValue("Persistence:MigrationOnly", false))
{
    return;
}

app.MapHisHopeHealthEndpoints();
app.MapManufacturingServiceEndpoints();

app.Run();

public partial class Program { }
