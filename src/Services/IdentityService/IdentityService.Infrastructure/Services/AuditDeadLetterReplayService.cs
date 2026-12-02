using System.Diagnostics.Metrics;
using His.Hope.IdentityService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Infrastructure.Services;

public sealed record AuditDeadLetterReplayResult(
    bool LockAcquired,
    int Inserted,
    int Duplicates,
    int Poison,
    long Remaining);

/// <summary>
/// Puts dead-lettered audit entries back into <c>audit_logs</c> (<c>Audit:DeadLetter:ReplayMode=Worker</c>).
/// <list type="bullet">
/// <item>One replica at a time (Redis lock); each run is bounded.</item>
/// <item>Peeks items instead of popping them: an item leaves Redis only after its row exists, so a
/// crash or a database outage mid-run loses nothing.</item>
/// <item>Idempotent: the row id is the item's <c>AuditLogId</c>; an existing row means the entry
/// is already stored (an earlier ambiguous insert or an interrupted replay) and is not re-inserted.</item>
/// <item>Items that cannot be parsed move to <c>his_hope:audit_dlq_poison</c> (30-day TTL) instead of
/// blocking the list.</item>
/// </list>
/// Settings: <c>Audit:DeadLetter:ReplayIntervalSeconds</c> (300), <c>MaxEntriesPerRun</c> (500),
/// <c>RetentionDays</c> (8). Not registered in the Testing environment.
/// </summary>
public sealed class AuditDeadLetterReplayService(
    IServiceScopeFactory scopeFactory,
    IConnectionMultiplexer redis,
    IConfiguration configuration,
    ILogger<AuditDeadLetterReplayService> logger,
    TimeProvider? timeProvider = null) : BackgroundService
{
    public const string LockKey = "hishop:identity:audit-dlq:replay-lock";
    private const int PageSize = 50;

    private static readonly Meter Meter = new("His.Hope.Identity.Audit");
    private static readonly Counter<long> Replayed =
        Meter.CreateCounter<long>("audit_dlq_replayed_total", description: "Dead-lettered audit entries inserted by the replay worker");
    private static readonly Counter<long> Duplicates =
        Meter.CreateCounter<long>("audit_dlq_replay_duplicates_total", description: "Dead-lettered audit entries already present in audit_logs");
    private static readonly Counter<long> PoisonItems =
        Meter.CreateCounter<long>("audit_dlq_poison_total", description: "Dead-letter items that could not be parsed");

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(
            configuration.GetValue("Audit:DeadLetter:ReplayIntervalSeconds", 300), 30, 86_400));
        using var timer = new PeriodicTimer(interval);
        try
        {
            do
            {
                try
                {
                    var result = await ReplayOnceAsync(stoppingToken);
                    if (result.Inserted + result.Duplicates + result.Poison > 0)
                    {
                        logger.LogInformation(
                            "Audit dead-letter replay: {Inserted} inserted, {Duplicates} already stored, {Poison} unreadable, {Remaining} remaining.",
                            result.Inserted, result.Duplicates, result.Poison, result.Remaining);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning(exception, "Audit dead-letter replay failed; the entries stay queued and the next run retries.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task<AuditDeadLetterReplayResult> ReplayOnceAsync(CancellationToken ct)
    {
        var retentionDays = configuration.GetValue("Audit:DeadLetter:RetentionDays", AuditDeadLetterQueue.DefaultRetentionDays);
        var maxEntries = Math.Clamp(configuration.GetValue("Audit:DeadLetter:MaxEntriesPerRun", 500), 1, 10_000);
        var now = _time.GetUtcNow().UtcDateTime;
        var database = redis.GetDatabase();

        await using var lease = await new IdentityRedisLock(redis).TryAcquireAsync(LockKey, TimeSpan.FromMinutes(5));
        if (lease is null)
            return new AuditDeadLetterReplayResult(false, 0, 0, 0, await AuditDeadLetterQueue.TotalSizeAsync(database, now, retentionDays));

        int inserted = 0, duplicates = 0, poison = 0;
        // Oldest day first: those lists expire first.
        foreach (var key in AuditDeadLetterQueue.RetainedKeys(now, retentionDays).Reverse())
        {
            while (inserted + duplicates + poison < maxEntries)
            {
                var page = await database.ListRangeAsync(key, 0, PageSize - 1);
                if (page.Length == 0)
                    break;

                foreach (var item in page)
                {
                    if (inserted + duplicates + poison >= maxEntries)
                        break;
                    ct.ThrowIfCancellationRequested();
                    var raw = item.ToString();
                    if (!AuditDeadLetterQueue.TryParse(raw, out var entry, out var auditLogId))
                    {
                        await database.ListRightPushAsync(AuditDeadLetterQueue.PoisonKey, item);
                        await database.KeyExpireAsync(AuditDeadLetterQueue.PoisonKey, TimeSpan.FromDays(30));
                        await database.ListRemoveAsync(key, item, 1);
                        PoisonItems.Add(1);
                        poison++;
                        logger.LogWarning("Moved an unreadable audit dead-letter item from {Key} to {PoisonKey}.", key, AuditDeadLetterQueue.PoisonKey);
                        continue;
                    }

                    if (await InsertIfMissingAsync(entry, auditLogId, ct))
                    {
                        Replayed.Add(1);
                        inserted++;
                    }
                    else
                    {
                        Duplicates.Add(1);
                        duplicates++;
                    }

                    // Only now, with the row stored, does the item leave the queue.
                    await database.ListRemoveAsync(key, item, 1);
                }
            }
        }

        var remaining = await AuditDeadLetterQueue.TotalSizeAsync(database, now, retentionDays);
        return new AuditDeadLetterReplayResult(true, inserted, duplicates, poison, remaining);
    }

    /// <returns>True when the row was inserted, false when a row with this id already exists.</returns>
    private async Task<bool> InsertIfMissingAsync(His.Hope.Infrastructure.Audit.PhiAuditEntry entry, Guid auditLogId, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        if (await db.AuditLogs.AsNoTracking().IgnoreQueryFilters().AnyAsync(row => row.Id == auditLogId, ct))
            return false;

        db.AuditLogs.Add(AuditDeadLetterQueue.ToAuditLog(entry, auditLogId));
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Lost a race with another writer of the same id: the entry is stored.
            if (await ExistsAsync(auditLogId, ct))
                return false;
            throw;
        }
    }

    private async Task<bool> ExistsAsync(Guid auditLogId, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>()
            .AuditLogs.AsNoTracking().IgnoreQueryFilters().AnyAsync(row => row.Id == auditLogId, ct);
    }
}
