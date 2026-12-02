using System.Security.Cryptography;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>The audit chain key shared by the fixture (Mode=Sha256) and the HMAC writer below.</summary>
public static class AuditIntegrityTestKey
{
    public const string KeyId = "integration-audit-v1";
    public static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
}

/// <summary>
/// HMAC rows written through the real DbContext path on PostgreSQL, after legacy rows, verified
/// by the scheduled verifier (mixed chain), and tampering of a keyed row detected.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class AuditLogIntegrityHmacPostgresTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task Hmac_rows_after_legacy_rows_verify_and_tampering_is_detected()
    {
        // Legacy row through the service's own context (fixture Mode=Sha256).
        await using var scope = fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var redis = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        db.AuditLogs.Add(NewEntry("hmac-legacy"));
        await db.SaveChangesAsync();

        // Keyed rows through a context whose application services carry Mode=Hmac.
        var hmacServices = new ServiceCollection()
            .AddSingleton<IAuditIntegrityKeyring>(new AuditIntegrityKeyring(
                AuditIntegrityMode.Hmac,
                AuditIntegrityTestKey.KeyId,
                new Dictionary<string, byte[]> { [AuditIntegrityTestKey.KeyId] = AuditIntegrityTestKey.Key }))
            .BuildServiceProvider();
        var keyed = NewEntry("hmac-keyed");
        await using (var writer = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(fixture.PostgresConnectionString)
            .UseApplicationServiceProvider(hmacServices)
            .Options))
        {
            writer.AuditLogs.Add(keyed);
            writer.AuditLogs.Add(NewEntry("hmac-keyed-2"));
            await writer.SaveChangesAsync();
        }

        var stored = await db.AuditLogs.AsNoTracking().SingleAsync(item => item.Id == keyed.Id);
        Assert.Equal(AuditIntegrityTestKey.KeyId, stored.IntegrityKeyId);
        Assert.NotEqual(AuditLogIntegrity.ComputeHash(stored, stored.PreviousIntegrityHash), stored.IntegrityHash);

        await redis.KeyDeleteAsync(AuditIntegrityVerifier.CheckpointKey);
        var clean = await AuditIntegrityVerifier.VerifyAsync(db, redis, fullScan: true, CancellationToken.None);
        Assert.True(clean.IsValid, $"{clean.FailureReason} at {clean.FailedSequence}");

        await db.AuditLogs.Where(item => item.Id == keyed.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ResourceId, "TAMPERED"));
        try
        {
            var tampered = await AuditIntegrityVerifier.VerifyAsync(db, redis, fullScan: true, CancellationToken.None);
            Assert.False(tampered.IsValid);
            Assert.Equal("hash-mismatch", tampered.FailureReason);
            Assert.Equal(stored.IntegritySequence, tampered.FailedSequence);

            // Without the key the keyed row cannot be checked at all.
            var withoutKey = await AuditIntegrityVerifier.VerifyAsync(db, redis, fullScan: true, CancellationToken.None,
                AuditIntegrityKeyring.Legacy);
            Assert.Equal("unknown-integrity-key", withoutKey.FailureReason);
        }
        finally
        {
            await db.AuditLogs.Where(item => item.Id == keyed.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ResourceId, keyed.ResourceId));
            await redis.KeyDeleteAsync(AuditIntegrityVerifier.CheckpointKey);
        }
    }

    private static AuditLog NewEntry(string userId) => new()
    {
        UserId = userId,
        Action = "READ",
        ResourceType = "AuditChainHmacTest",
        ResourceId = Guid.NewGuid().ToString("N"),
        Timestamp = DateTime.UtcNow
    };
}
