using System.Net;
using FluentAssertions;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;
using Xunit;

/// <summary>
/// Plan 3.2 and 3.3: health probes and the Prometheus endpoint of ManufacturingService.
/// </summary>
[Collection("ManufacturingIntegration")]
public sealed class ManufacturingOperationalEndpointsTests
{
    // Nothing listens on port 1; Timeout=2 keeps the failing connect short.
    private const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=manufacturing;Username=nobody;Password=nothing;Timeout=2;Pooling=false";

    [Fact]
    public async Task Readiness_fails_without_the_database_while_liveness_stays_healthy()
    {
        await using var factory = CreateFactory(UnreachableDatabase);
        using var client = factory.CreateClient();

        var ready = await client.GetAsync("/health/ready");
        var live = await client.GetAsync("/health/live");

        ready.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ready.Content.ReadAsStringAsync()).Should().Be("Unhealthy");
        live.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.Content.ReadAsStringAsync()).Should().Be("Healthy");
    }

    [Fact]
    public async Task Readiness_is_healthy_when_the_database_is_reachable()
    {
        await using var postgres = new PostgreSqlBuilder()
            .WithImage("postgres:16-alpine")
            .WithDatabase("manufacturinghealth")
            .WithUsername("testuser")
            .WithPassword("testpass123!")
            .WithCleanUp(true)
            .Build();
        await postgres.StartAsync();
        await using var factory = CreateFactory(postgres.GetConnectionString());
        using var client = factory.CreateClient();

        var ready = await client.GetAsync("/health/ready");

        ready.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Metrics_are_served_anonymously_in_prometheus_format_with_the_manufacturing_meter()
    {
        await using var factory = CreateFactory(UnreachableDatabase);
        using var client = factory.CreateClient();
        ManufacturingMetrics.RecordSignatureRequired("signature_reason_required");
        ManufacturingMetrics.RecordConcurrencyConflict("if_match");
        ManufacturingMetrics.RecordOutboxPublished("Manufacturing.MetricsTest.v1");
        ManufacturingMetrics.SetOutboxSnapshot("metrics-test", new ManufacturingMetrics.OutboxSnapshot(4, 1, 2, DateTime.UtcNow.AddMinutes(-3)));

        var response = await client.GetAsync("/metrics");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("manufacturing_signature_required_total");
        body.Should().Contain("manufacturing_concurrency_conflicts_total");
        body.Should().Contain("manufacturing_outbox_published_total");
        body.Should().Contain("manufacturing_outbox_messages{");
        body.Should().Contain("manufacturing_outbox_oldest_pending_age_seconds");
    }

    private static WebApplicationFactory<Program> CreateFactory(string connectionString) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:ManufacturingDb", connectionString);
            builder.UseSetting("ConnectionStrings:ManufacturingDb_customer_acme", connectionString);
            builder.UseSetting("Persistence:RunMigrationsOnStartup", "false");
            builder.UseSetting("Manufacturing:SeedDemoData", "false");
            builder.UseSetting("TenantRls:Enabled", "false");
            // The probes are anonymous; the JWT handler still validates its options on every request.
            builder.UseSetting("Jwt:AllowHttp", "true");
            builder.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });
}
