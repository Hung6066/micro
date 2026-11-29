using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Api.Metrics;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using Xunit;
using Xunit.Abstractions;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Zero Trust 3.7: the scorecard published as Prometheus gauges on /metrics.
/// The refresh hosted service is not registered in the Testing environment,
/// so these tests drive one refresh by hand and scrape the real endpoint.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class ZeroTrustScorecardMetricsTests(IdentityServiceTestFixture fixture, ITestOutputHelper output)
{
    private static readonly string Scorecard = $"{IdentityApiRoutes.AdminIam}/zero-trust/scorecard";

    [Fact]
    public async Task Builder_reports_the_same_metric_keys_as_the_endpoint()
    {
        using var session = await fixture.CreateAuthenticatedSessionAsync();
        var response = await session.GetWithCookiesAsync(Scorecard);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var endpointKeys = body.GetProperty("metrics").EnumerateArray()
            .Select(metric => metric.GetProperty("key").GetString()).ToArray();

        await using var scope = fixture.Services.CreateAsyncScope();
        var built = await ZeroTrustScorecardBuilder.BuildAsync(
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>(),
            TimeProvider.System,
            CancellationToken.None);

        Assert.Equal(endpointKeys, built.Metrics.Select(metric => metric.Key).ToArray());
        Assert.Contains("mfa_coverage", endpointKeys);
    }

    [Theory]
    [InlineData("green", 0)]
    [InlineData("amber", 1)]
    [InlineData("red", 2)]
    [InlineData("unknown", 2)]
    public void Status_maps_to_zero_one_two(string status, int expected) =>
        Assert.Equal(expected, ZeroTrustScorecardMetrics.StatusValue(status));

    [Fact]
    public async Task One_refresh_publishes_the_scorecard_on_the_metrics_endpoint()
    {
        var metrics = fixture.Services.GetRequiredService<ZeroTrustScorecardMetrics>();
        var service = new ZeroTrustScorecardMetricsService(
            fixture.Services.GetRequiredService<IServiceScopeFactory>(), metrics,
            fixture.Services.GetRequiredService<IConfiguration>(), TimeProvider.System,
            NullLogger<ZeroTrustScorecardMetricsService>.Instance);

        Assert.True(await service.RefreshOnceAsync(CancellationToken.None));
        var scrape = await ScrapeAsync();
        var lines = ZeroTrustLines(scrape);
        foreach (var line in lines)
            output.WriteLine(line);

        Assert.Contains(lines, line => line.StartsWith("identity_zero_trust_overall_status ", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("identity_zero_trust_metric_status{", StringComparison.Ordinal) &&
                                       line.Contains("key=\"mfa_coverage\"", StringComparison.Ordinal) &&
                                       line.Contains("pillar=\"identity\"", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("identity_zero_trust_metric_value{", StringComparison.Ordinal) &&
                                       line.Contains("key=\"mfa_coverage\"", StringComparison.Ordinal) &&
                                       line.Contains("unit=\"%\"", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("identity_zero_trust_metric_target{", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("identity_zero_trust_scorecard_timestamp_seconds ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_that_leaves_the_scorecard_stops_being_reported()
    {
        var metrics = fixture.Services.GetRequiredService<ZeroTrustScorecardMetrics>();
        ZeroTrustEndpoints.ScorecardMetric Metric(string key) => new(key, key, "identity", 1, "count", 0, "amber", "detail");

        metrics.Publish(new ZeroTrustEndpoints.Scorecard(DateTime.UtcNow, "amber",
            [Metric("mfa_coverage"), Metric("vanishing_test_metric")]), DateTimeOffset.UtcNow);
        Assert.Contains(ZeroTrustLines(await ScrapeAsync()), line => line.Contains("key=\"vanishing_test_metric\"", StringComparison.Ordinal));

        metrics.Publish(new ZeroTrustEndpoints.Scorecard(DateTime.UtcNow, "amber", [Metric("mfa_coverage")]), DateTimeOffset.UtcNow);
        var after = ZeroTrustLines(await ScrapeAsync());
        foreach (var line in after)
            output.WriteLine(line);
        Assert.DoesNotContain(after, line => line.Contains("key=\"vanishing_test_metric\"", StringComparison.Ordinal));
        Assert.Contains(after, line => line.Contains("key=\"mfa_coverage\"", StringComparison.Ordinal));
        Assert.DoesNotContain(after, line => line.Contains("detail", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_previous_values_and_timestamp()
    {
        var metrics = fixture.Services.GetRequiredService<ZeroTrustScorecardMetrics>();
        var refreshedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        metrics.Publish(new ZeroTrustEndpoints.Scorecard(DateTime.UtcNow, "red",
            [new("mfa_coverage", "MFA", "identity", 10, "%", 100, "red", null)]), refreshedAt);

        // A scope without a database context makes the build fail.
        var broken = new ServiceCollection().BuildServiceProvider();
        var service = new ZeroTrustScorecardMetricsService(
            broken.GetRequiredService<IServiceScopeFactory>(), metrics,
            fixture.Services.GetRequiredService<IConfiguration>(), TimeProvider.System,
            NullLogger<ZeroTrustScorecardMetricsService>.Instance);
        Assert.False(await service.RefreshOnceAsync(CancellationToken.None));

        var lines = ZeroTrustLines(await ScrapeAsync());
        Assert.Contains(lines, line => line.StartsWith("identity_zero_trust_scorecard_timestamp_seconds ", StringComparison.Ordinal) &&
                                       line.Contains(" 1700000000", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("identity_zero_trust_overall_status ", StringComparison.Ordinal) &&
                                       line.Contains(" 2", StringComparison.Ordinal));
    }

    private async Task<string> ScrapeAsync()
    {
        // The Prometheus exporter caches its response briefly; wait it out so each scrape is fresh.
        await Task.Delay(TimeSpan.FromMilliseconds(1100));
        var response = await fixture.AnonymousClient.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static string[] ZeroTrustLines(string scrape) =>
        scrape.Split('\n').Select(line => line.TrimEnd('\r'))
            .Where(line => line.Contains("identity_zero_trust_", StringComparison.Ordinal)).ToArray();
}

/// <summary>Zero Trust tests attach groups to any IAM scope; create one when a filtered run has none yet.</summary>
internal static class ZeroTrustTestScopes
{
    public static async Task<Guid> AnyScopeIdAsync(IdentityDbContext db)
    {
        var existing = await db.IamScopes.Select(item => item.Id).FirstOrDefaultAsync();
        if (existing != Guid.Empty)
            return existing;
        var scope = new IamScope { Key = $"tenant-zero-trust-{Guid.NewGuid():N}", DisplayName = "Zero Trust test tenant", Kind = "tenant" };
        db.IamScopes.Add(scope);
        await db.SaveChangesAsync();
        return scope.Id;
    }
}
