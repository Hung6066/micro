using System.Diagnostics.Metrics;
using His.Hope.IdentityService.Api.Endpoints;
using His.Hope.IdentityService.Infrastructure.Persistence;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Metrics;

/// <summary>
/// Zero Trust 3.7: the scorecard as Prometheus gauges. The instruments are observable,
/// so each scrape reports exactly the metrics of the last successful refresh: a key that
/// leaves the scorecard stops being reported. Labels are key, pillar and unit only.
/// The meter name is on the identity service's OpenTelemetry allow-list, and the
/// instrument names already use underscores and carry no unit, so the Prometheus
/// exporter publishes them unchanged.
/// </summary>
public sealed class ZeroTrustScorecardMetrics : IDisposable
{
    public const string MeterName = "His.Hope.Identity";

    private readonly Meter _meter = new(MeterName, "1.0.0");
    private volatile Snapshot? _snapshot;

    private sealed record Snapshot(ZeroTrustEndpoints.Scorecard Scorecard, long RefreshedAtUnixSeconds);

    public ZeroTrustScorecardMetrics()
    {
        _meter.CreateObservableGauge("identity_zero_trust_metric_value",
            () => Measure(metric => metric.Value, includeUnit: true),
            description: "Zero Trust scorecard metric value");
        _meter.CreateObservableGauge("identity_zero_trust_metric_target",
            () => Measure(metric => metric.Target, includeUnit: true),
            description: "Zero Trust scorecard metric target");
        _meter.CreateObservableGauge("identity_zero_trust_metric_status",
            () => Measure(metric => StatusValue(metric.Status), includeUnit: false),
            description: "Zero Trust scorecard metric status: 0 green, 1 amber, 2 red");
        _meter.CreateObservableGauge("identity_zero_trust_overall_status",
            () => _snapshot is { } snapshot
                ? [new Measurement<double>(StatusValue(snapshot.Scorecard.Overall))]
                : Array.Empty<Measurement<double>>(),
            description: "Zero Trust scorecard overall status: 0 green, 1 amber, 2 red");
        _meter.CreateObservableGauge("identity_zero_trust_scorecard_timestamp_seconds",
            () => _snapshot is { } snapshot
                ? [new Measurement<long>(snapshot.RefreshedAtUnixSeconds)]
                : Array.Empty<Measurement<long>>(),
            description: "Unix time of the last successful Zero Trust scorecard refresh");
    }

    /// <summary>Maps a scorecard status to the gauge value: green 0, amber 1, anything else 2 (red).</summary>
    public static int StatusValue(string status) => status switch
    {
        "green" => 0,
        "amber" => 1,
        _ => 2
    };

    public void Publish(ZeroTrustEndpoints.Scorecard scorecard, DateTimeOffset refreshedAt) =>
        _snapshot = new Snapshot(scorecard, refreshedAt.ToUnixTimeSeconds());

    private IEnumerable<Measurement<double>> Measure(Func<ZeroTrustEndpoints.ScorecardMetric, double> value, bool includeUnit)
    {
        if (_snapshot is not { } snapshot)
            return [];
        return snapshot.Scorecard.Metrics.Select(metric =>
        {
            KeyValuePair<string, object?>[] tags = includeUnit
                ? [new("key", metric.Key), new("pillar", metric.Pillar), new("unit", metric.Unit)]
                : [new("key", metric.Key), new("pillar", metric.Pillar)];
            return new Measurement<double>(value(metric), tags);
        }).ToArray();
    }

    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// Refreshes <see cref="ZeroTrustScorecardMetrics"/> every
/// ZeroTrust:Scorecard:MetricsRefreshMinutes (default 5, 1..60) unless
/// ZeroTrust:Scorecard:MetricsEnabled is false. A failed refresh keeps the previous values.
/// </summary>
public sealed class ZeroTrustScorecardMetricsService(
    IServiceScopeFactory scopeFactory,
    ZeroTrustScorecardMetrics metrics,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<ZeroTrustScorecardMetricsService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("ZeroTrust:Scorecard:MetricsEnabled", true))
            return;

        var interval = TimeSpan.FromMinutes(Math.Clamp(
            configuration.GetValue("ZeroTrust:Scorecard:MetricsRefreshMinutes", 5), 1, 60));
        try
        {
            await RefreshOnceAsync(stoppingToken);
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RefreshOnceAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Builds the scorecard in a fresh scope and publishes it; returns false when the refresh failed.</summary>
    public async Task<bool> RefreshOnceAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var scorecard = await ZeroTrustScorecardBuilder.BuildAsync(
                services.GetRequiredService<IdentityDbContext>(),
                services.GetRequiredService<IConfiguration>(),
                services.GetRequiredService<IConnectionMultiplexer>(),
                clock,
                ct);
            metrics.Publish(scorecard, clock.GetUtcNow());
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Zero Trust scorecard metrics refresh failed; keeping the previous values.");
            return false;
        }
    }
}
