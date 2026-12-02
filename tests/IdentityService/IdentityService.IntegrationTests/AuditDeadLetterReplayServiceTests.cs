using System.Text.Json;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.Infrastructure.Audit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Replay worker on real Redis and PostgreSQL. Each test runs at its own fake date so its
/// dead-letter lists cannot meet anything else in the suite.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class AuditDeadLetterReplayServiceTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Replays_all_retained_days_once_skips_stored_entries_and_quarantines_unreadable_items()
    {
        var now = UniqueDate();
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var today = AuditDeadLetterQueue.Key(now);
        var older = AuditDeadLetterQueue.Key(now.AddDays(-3));
        await redis.KeyDeleteAsync(AuditDeadLetterQueue.PoisonKey);

        var newEntry = NewEntry("dlq-new");
        var newId = Guid.NewGuid();
        var newItem = AuditDeadLetterQueue.Serialize(newEntry, newId);
        var legacyEntry = NewEntry("dlq-legacy");
        var legacyItem = JsonSerializer.Serialize(legacyEntry);
        var storedEntry = NewEntry("dlq-already-stored");
        var storedId = Guid.NewGuid();
        await using (var seed = fixture.Services.CreateAsyncScope())
        {
            // The first insert committed although the writer saw a failure.
            var db = seed.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.AuditLogs.Add(AuditDeadLetterQueue.ToAuditLog(storedEntry, storedId));
            await db.SaveChangesAsync();
        }

        await redis.ListRightPushAsync(older, [legacyItem, "not json"]);
        await redis.ListRightPushAsync(today, [newItem, newItem, AuditDeadLetterQueue.Serialize(storedEntry, storedId)]);

        var worker = CreateWorker(now);
        var result = await worker.ReplayOnceAsync(CancellationToken.None);

        Assert.True(result.LockAcquired);
        Assert.Equal(2, result.Inserted);
        Assert.Equal(2, result.Duplicates);
        Assert.Equal(1, result.Poison);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(0, await redis.ListLengthAsync(today));
        Assert.Equal(0, await redis.ListLengthAsync(older));
        Assert.Equal("not json", (string?)await redis.ListGetByIndexAsync(AuditDeadLetterQueue.PoisonKey, 0));

        await using (var verify = fixture.Services.CreateAsyncScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var replayed = await db.AuditLogs.AsNoTracking().SingleAsync(row => row.Id == newId);
            Assert.Equal("GET /api/test/dlq-new", replayed.Details);
            Assert.Equal(1, await db.AuditLogs.CountAsync(row => row.UserId == "dlq-legacy" && row.ResourceId == legacyEntry.ResourceId));
            Assert.Equal(1, await db.AuditLogs.CountAsync(row => row.Id == storedId));
        }

        // Replaying the same legacy item again (e.g. pushed by an old image) does not duplicate it.
        await redis.ListRightPushAsync(older, legacyItem);
        var again = await worker.ReplayOnceAsync(CancellationToken.None);
        Assert.Equal(0, again.Inserted);
        Assert.Equal(1, again.Duplicates);
        await redis.KeyDeleteAsync(AuditDeadLetterQueue.PoisonKey);
    }

    [Fact]
    public async Task Another_replica_holding_the_lock_leaves_the_queue_untouched()
    {
        var now = UniqueDate();
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var key = AuditDeadLetterQueue.Key(now);
        await redis.ListRightPushAsync(key, AuditDeadLetterQueue.Serialize(NewEntry("dlq-locked"), Guid.NewGuid()));
        await redis.StringSetAsync(AuditDeadLetterReplayService.LockKey, "other-replica", TimeSpan.FromMinutes(1));
        try
        {
            var result = await CreateWorker(now).ReplayOnceAsync(CancellationToken.None);

            Assert.False(result.LockAcquired);
            Assert.Equal(1, result.Remaining);
            Assert.Equal(1, await redis.ListLengthAsync(key));
        }
        finally
        {
            await redis.KeyDeleteAsync(AuditDeadLetterReplayService.LockKey);
            await redis.KeyDeleteAsync(key);
        }
    }

    private AuditDeadLetterReplayService CreateWorker(DateTime now) => new(
        fixture.Services.GetRequiredService<IServiceScopeFactory>(),
        fixture.Services.GetRequiredService<IConnectionMultiplexer>(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Audit:DeadLetter:RetentionDays"] = "8"
        }).Build(),
        NullLogger<AuditDeadLetterReplayService>.Instance,
        new FixedTimeProvider(now));

    private static DateTime UniqueDate() =>
        new DateTime(2001, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(Random.Shared.Next(0, 2_500_000));

    private static PhiAuditEntry NewEntry(string userId) => new()
    {
        UserId = userId,
        ResourceType = "DeadLetterTest",
        ResourceId = Guid.NewGuid().ToString("N"),
        Action = "READ",
        HttpMethod = "GET",
        Path = $"/api/test/{userId}",
        Timestamp = DateTime.UtcNow
    };

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }
}
