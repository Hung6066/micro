using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Threading.Channels;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.Infrastructure.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.Retry;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Infrastructure.Services;

public class DatabaseAuditBackgroundService : BackgroundService
{
    private static readonly Meter Meter = new("His.Hope.Identity.Audit");
    private static readonly Counter<long> WritesTotal = Meter.CreateCounter<long>("audit_writes_total", description: "Total audit events written to DB");
    private static readonly Counter<long> LossTotal = Meter.CreateCounter<long>("audit_loss_total", description: "Audit events lost after retries exhausted");
    private long _dlqSize;
    private readonly AuditDeadLetterReplayMode _replayMode;

    private const int BatchSize = 10;

    private readonly Channel<PhiAuditEntry> _channel;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConnectionMultiplexer? _redis;
    private readonly ILogger<DatabaseAuditBackgroundService> _logger;
    private readonly ResiliencePipeline _retryPipeline;

    public DatabaseAuditBackgroundService(
        Channel<PhiAuditEntry> channel,
        IServiceScopeFactory scopeFactory,
        IConnectionMultiplexer? redis,
        ILogger<DatabaseAuditBackgroundService> logger,
        IConfiguration? configuration = null)
    {
        _channel = channel;
        _scopeFactory = scopeFactory;
        _redis = redis;
        _logger = logger;
        // Legacy (default) keeps the in-process re-queue loop below; Worker hands replay to
        // AuditDeadLetterReplayService; Off disables replay.
        _replayMode = AuditDeadLetterQueue.ResolveReplayMode(configuration?[AuditDeadLetterQueue.ReplayModeKey]);

        Meter.CreateObservableGauge("audit_dlq_size", () => _dlqSize, description: "Dead-letter queue size");

        _retryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                OnRetry = args =>
                {
                    _logger.LogWarning(
                        "Audit DB write attempt {Attempt}/{MaxRetries} failed: {Message}",
                        args.AttemptNumber + 1, 3,
                        args.Outcome.Exception?.Message);
                    return default;
                }
            })
            .Build();
    }

    /// <summary>
    /// Entries that could not be written go to a Redis list that expires after
    /// seven days; nothing used to read it back, so an outage longer than the
    /// retry window lost audit records for good. This puts them back on the
    /// normal write path once writes work again.
    /// </summary>
    private async Task ReplayDeadLettersAsync(CancellationToken ct)
    {
        if (_redis is null)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    var db = _redis.GetDatabase();
                    var replayed = 0;
                    for (var day = 0; day <= 7 && replayed < 200; day++)
                    {
                        var key = $"his_hope:audit_dlq:{DateTime.UtcNow.AddDays(-day):yyyy-MM-dd}";
                        while (replayed < 200)
                        {
                            var value = await db.ListLeftPopAsync(key);
                            if (value.IsNull)
                                break;
                            if (JsonSerializer.Deserialize<PhiAuditEntry>(value.ToString()) is not { } entry)
                                continue;
                            await _channel.Writer.WriteAsync(entry, ct);
                            replayed++;
                        }
                    }
                    if (replayed > 0)
                        _logger.LogInformation("Replayed {Count} audit entries from the dead-letter queue.", replayed);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Audit dead-letter replay failed; it will be retried.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_replayMode == AuditDeadLetterReplayMode.Legacy)
            _ = ReplayDeadLettersAsync(stoppingToken);
        var batch = new List<PhiAuditEntry>(BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                batch.Clear();

                while (batch.Count < BatchSize)
                {
                    if (batch.Count == 0)
                    {
                        var entry = await _channel.Reader.ReadAsync(stoppingToken);
                        batch.Add(entry);
                    }
                    else
                    {
                        if (_channel.Reader.TryRead(out var entry))
                            batch.Add(entry);
                        else
                            break;
                    }
                }

                await ProcessBatchAsync(batch, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error in audit background processor");
            }
        }

        await DrainRemainingAsync();
    }

    private async Task ProcessBatchAsync(List<PhiAuditEntry> batch, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        foreach (var entry in batch)
        {
            var success = false;
            // One id per entry for every attempt and for the dead-letter item: a retry after
            // an insert that did commit fails on the key instead of writing a duplicate, and
            // the replay worker recognises the row by this id.
            var auditLogId = Guid.NewGuid();
            try
            {
                    await _retryPipeline.ExecuteAsync(
                        async cancel =>
                        {
                            // A failed insert stays tracked; without this every retry
                            // and every later entry in the batch fails with it.
                            db.ChangeTracker.Clear();
                            // Same mapping (column limits included) as the dead-letter replay.
                            db.AuditLogs.Add(AuditDeadLetterQueue.ToAuditLog(entry, auditLogId));
                            await db.SaveChangesAsync(cancel);
                        },
                        ct);

                WritesTotal.Add(1);
                success = true;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Audit event permanently failed for {ResourceType}/{ResourceId} after retries exhausted. Entry: {@Entry}",
                    entry.ResourceType, entry.ResourceId, entry);
            }

            if (!success)
            {
                LossTotal.Add(1);
                await TryPushToDeadLetterAsync(entry, auditLogId);
            }
        }

        _dlqSize = await TryGetDlqSizeAsync();
    }

    private async Task TryPushToDeadLetterAsync(PhiAuditEntry entry, Guid auditLogId)
    {
        if (_redis is null)
            return;

        try
        {
            var db = _redis.GetDatabase();
            var key = AuditDeadLetterQueue.Key(DateTime.UtcNow);
            var json = AuditDeadLetterQueue.Serialize(entry, auditLogId);
            await db.ListRightPushAsync(key, json);
            await db.KeyExpireAsync(key, TimeSpan.FromDays(7));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to push audit entry to Redis DLQ for {ResourceType}/{ResourceId}",
                entry.ResourceType, entry.ResourceId);
        }
    }

    private async Task<long> TryGetDlqSizeAsync()
    {
        if (_redis is null)
            return 0;

        try
        {
            var db = _redis.GetDatabase();
            var key = AuditDeadLetterQueue.Key(DateTime.UtcNow);
            // audit_dlq_size stays "today" (existing alerts); audit_dlq_total_size covers all retained days.
            await AuditDeadLetterQueue.TotalSizeAsync(db, DateTime.UtcNow);
            return await db.ListLengthAsync(key);
        }
        catch
        {
            return 0;
        }
    }

    private async Task DrainRemainingAsync()
    {
        _channel.Writer.TryComplete();

        var remaining = new List<PhiAuditEntry>();
        while (_channel.Reader.TryRead(out var entry))
            remaining.Add(entry);

        if (remaining.Count > 0)
        {
            _logger.LogInformation("Draining {Count} remaining audit entries before shutdown", remaining.Count);

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

                foreach (var entry in remaining)
                {
                    db.AuditLogs.Add(new Domain.Entities.AuditLog
                    {
                        Id = Guid.NewGuid(),
                        UserId = DatabaseAuditService.Fit(entry.UserId, 100) ?? string.Empty,
                        Action = DatabaseAuditService.Fit(entry.Action, 50) ?? string.Empty,
                        ResourceType = DatabaseAuditService.Fit(entry.ResourceType, 100) ?? string.Empty,
                        ResourceId = DatabaseAuditService.Fit(entry.ResourceId, 100),
                        Details = DatabaseAuditService.Fit($"{entry.HttpMethod} {entry.Path}", 2000),
                        IpAddress = DatabaseAuditService.Fit(entry.ClientIp, 50),
                        UserAgent = DatabaseAuditService.Fit(entry.UserAgent, 500),
                        Timestamp = entry.Timestamp
                    });
                }

                await db.SaveChangesAsync(CancellationToken.None);
                WritesTotal.Add(remaining.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to drain {Count} remaining audit entries during shutdown", remaining.Count);
            }
        }
    }
}
