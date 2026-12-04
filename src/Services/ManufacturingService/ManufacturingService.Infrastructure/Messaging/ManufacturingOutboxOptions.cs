using Microsoft.Extensions.Configuration;

/// <summary>Configuration section <c>Outbox</c> of ManufacturingService (plan 3.4).</summary>
public sealed class ManufacturingOutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>When false the dispatcher does not start.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Rows claimed per database and cycle (FOR UPDATE SKIP LOCKED), 1–500.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>Publish attempts before a row is marked Failed, 1–100.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>Seconds a claimed row stays Processing before another dispatcher may reclaim it.</summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>Wait between cycles when nothing was due, in milliseconds.</summary>
    public int PollIntervalMilliseconds { get; set; } = 2000;

    /// <summary>First retry delay after a failed attempt; doubles per attempt up to <see cref="RetryMaxDelaySeconds"/>.</summary>
    public int RetryBaseDelaySeconds { get; set; } = 5;

    public int RetryMaxDelaySeconds { get; set; } = 300;

    /// <summary>Seconds to wait for the broker to confirm a published batch.</summary>
    public int ConfirmTimeoutSeconds { get; set; } = 10;

    /// <summary>Seconds between two refreshes of the outbox gauges.</summary>
    public int StatsIntervalSeconds { get; set; } = 15;

    public static ManufacturingOutboxOptions Read(IConfiguration configuration)
    {
        var options = new ManufacturingOutboxOptions();
        configuration.GetSection(SectionName).Bind(options);
        options.BatchSize = Math.Clamp(options.BatchSize, 1, 500);
        options.MaxAttempts = Math.Clamp(options.MaxAttempts, 1, 100);
        options.LeaseSeconds = Math.Clamp(options.LeaseSeconds, 5, 3600);
        options.PollIntervalMilliseconds = Math.Clamp(options.PollIntervalMilliseconds, 50, 60_000);
        options.RetryBaseDelaySeconds = Math.Clamp(options.RetryBaseDelaySeconds, 0, 3600);
        options.RetryMaxDelaySeconds = Math.Clamp(options.RetryMaxDelaySeconds, options.RetryBaseDelaySeconds, 86_400);
        options.ConfirmTimeoutSeconds = Math.Clamp(options.ConfirmTimeoutSeconds, 1, 120);
        options.StatsIntervalSeconds = Math.Clamp(options.StatsIntervalSeconds, 1, 3600);
        return options;
    }

    /// <summary>Delay before the next attempt after <paramref name="attempts"/> failed ones.</summary>
    public TimeSpan RetryDelay(int attempts)
    {
        if (RetryBaseDelaySeconds == 0)
            return TimeSpan.Zero;
        var seconds = RetryBaseDelaySeconds * Math.Pow(2, Math.Clamp(attempts - 1, 0, 20));
        return TimeSpan.FromSeconds(Math.Min(RetryMaxDelaySeconds, seconds));
    }
}
