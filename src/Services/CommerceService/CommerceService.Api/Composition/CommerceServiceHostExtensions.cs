using OpenTelemetry.Metrics;
using His.Hope.Observability.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection.Extensions;
using His.Hope.AspNetCore.Authentication;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.Authorization;
using His.Hope.CommerceService.Application;
using His.Hope.CommerceService.Api.Middleware;
using His.Hope.CommerceService.Infrastructure.Persistence;
using His.Hope.Configuration;
using His.Hope.Infrastructure.Middleware;
using His.Hope.Infrastructure.Security;
using His.Hope.ServiceDefaults;
using His.Hope.Secrets;

namespace His.Hope.CommerceService.Api;

internal static class CommerceServiceHostExtensions
{
    public static IServiceCollection AddCommerceServiceHost(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.AddHisHopeTenantPlacement(configuration);
        services.AddHisHopeServicePlatform(configuration, "commerce-service");
        services.AddCommerceApplication();
        services.AddCommerceInfrastructure(configuration, environment);
        services.AddHealthChecks().AddCheck(
            "commerce-process",
            () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(),
            tags: ["live", "ready"])
            .AddCheck<CommerceDatabaseHealthCheck>("commerce-database", timeout: TimeSpan.FromSeconds(5), tags: ["ready"]);
        services.AddSingleton(sp =>
            (sp.GetRequiredService<IConfiguration>().GetSection("Commerce:Pricing").Get<His.Hope.CommerceService.Application.Pricing.CommercePricingPolicy>()
             ?? His.Hope.CommerceService.Application.Pricing.CommercePricingPolicy.Default).Normalize());
        services.AddSingleton<CommerceStore>();
        services.AddMemoryCache();
        services.AddOptions<CommerceOrganizationsOptions>().Bind(configuration.GetSection(CommerceOrganizationsOptions.SectionName));
        services.AddSingleton<CommerceBuyerContextResolver>();
        services.AddOptions<His.Hope.CommerceService.Application.Pricing.CommerceShippingOptions>()
            .Bind(configuration.GetSection(His.Hope.CommerceService.Application.Pricing.CommerceShippingOptions.SectionName));
        services.AddOptions<CommerceBuyerInvitationOptions>().Bind(configuration.GetSection(CommerceBuyerInvitationOptions.SectionName));
        services.AddHttpClient(CommerceIdentityTokens.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
        services.TryAddSingleton<CommerceIdentityTokens>();
        services.TryAddSingleton<ICommerceBuyerAccountProvisioner, IdentityBuyerAccountProvisioner>();
        services.ConfigureOpenTelemetryMeterProvider(
            metrics => metrics.AddMeter(His.Hope.CommerceService.Infrastructure.Observability.CommerceMetrics.MeterName));
        services.TryAddSingleton<His.Hope.CommerceService.Api.Middleware.ICommerceSupportElevationVerifier,
            IdentitySupportElevationVerifier>(); // refuses every elevation until the workload client is configured

        services.AddHisHopeRedisDataProtection(
            configuration,
            environment,
            "His.Hope.CommerceService",
            "HisHope:CommerceService:DataProtection:Keys");

        services.AddHisHopeDpopValidation();
        His.Hope.AspNetCore.Authentication.JwtAuthenticationExtensions.AddHisHopeJwtAuthentication(services, configuration);
        services.AddHisHopeAuthorization();
        services.AddAuthorizationBuilder().AddCommerceAuthorizationPolicies();
        return services;
    }

    public static WebApplication UseCommerceServiceHost(this WebApplication app)
    {
        app.UseGlobalExceptionHandler();
        // GET /metrics on the service port, before authentication and tenant resolution: the in-cluster Prometheus
        // agent scrapes it (openship repo, job openship-micro-commerceservice). The gateway only proxies
        // /api/v1/commerce/**, so it is not reachable from outside.
        app.UseHisHopePrometheusEndpoint();
        app.UseHisHopeServiceDefaults();
        app.UseDpopAuthorizationSchemeNormalization();
        app.UseAuthentication();
        app.UseDpopAccessTokenValidation();
        app.UseAuthorization();
        app.UseCommerceSecurity();
        app.UseMiddleware<His.Hope.CommerceService.Api.Middleware.CommerceConcurrencyMiddleware>();
        app.UseHisHopeTenantScope();
        return app;
    }
}
