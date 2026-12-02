using His.Hope.ContentService.Infrastructure;
using His.Hope.ContentService.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ContentService.Integration.Tests;

/// <summary>
/// The publishing outbox claim must work with the production retry-on-failure execution
/// strategy. Before the fix, ClaimAsync opened a user transaction outside the strategy, which
/// EF Core refuses, so every dispatcher cycle threw and no event was ever published.
/// </summary>
public sealed class ContentOutboxClaimTests
{
    [Fact]
    public async Task Claim_takes_the_oldest_due_message_under_a_lease_with_retry_on_failure()
    {
        var database = await ContentRlsTestDatabase.CreateAsync("content_outbox_claim", enforce: false);
        var options = new DbContextOptionsBuilder<ContentDbContext>()
            .UseNpgsql(database.OwnerConnectionString, npgsql => npgsql.EnableRetryOnFailure(3))
            .Options;

        var older = Guid.NewGuid();
        var newer = Guid.NewGuid();
        await using (var connection = new NpgsqlConnection(database.OwnerConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("""
                DELETE FROM content_publishing_outbox;
                INSERT INTO content_publishing_outbox (id, type, content, occurred_at, attempt_count)
                VALUES (@older, 'content.article.published', '{}', now() - interval '2 minutes', 0),
                       (@newer, 'content.article.published', '{}', now() - interval '1 minute', 0);
                """, connection);
            command.Parameters.AddWithValue("older", older);
            command.Parameters.AddWithValue("newer", newer);
            await command.ExecuteNonQueryAsync();
        }

        await using (var db = new ContentDbContext(options))
        {
            var first = await ContentPublishingOutboxClaiming.ClaimAsync(db, CancellationToken.None);
            Assert.NotNull(first);
            Assert.Equal(older, first!.Id);
            Assert.Equal(1, first.AttemptCount);
            Assert.True(first.LeaseUntil > DateTimeOffset.UtcNow);

            // The leased message is skipped; the next claim takes the other one.
            var second = await ContentPublishingOutboxClaiming.ClaimAsync(db, CancellationToken.None);
            Assert.Equal(newer, second!.Id);

            // Nothing due any more while both leases hold.
            Assert.Null(await ContentPublishingOutboxClaiming.ClaimAsync(db, CancellationToken.None));
        }

        NpgsqlConnection.ClearAllPools();
    }
}
