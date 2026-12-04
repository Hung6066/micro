using His.Hope.Contracts.Manufacturing;
using His.Hope.ManufacturingService.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Npgsql;

public sealed class ManufacturingIntegrationStore(
    IDbContextFactory<ManufacturingDbContext> dbFactory) : IManufacturingIntegrationStore
{
    public IReadOnlyList<EventReceiptDto> GetEventReceipts(string tenantKey, string? eventType, int limit)
    {
        // Receipts are a global table (no RLS); the tenant filter here is the isolation boundary.
        // Rows without a tenant (unattributable legacy receipts) are never returned.
        if (string.IsNullOrWhiteSpace(tenantKey)) return [];
        using var db = dbFactory.CreateDbContext();
        var query = db.EventReceipts.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(eventType))
            query = query.Where(x => x.EventType == eventType);

        return query.OrderByDescending(x => x.ReceivedAt)
            .Take(Math.Clamp(limit, 1, 100))
            .Select(x => new EventReceiptDto(x.Id, x.EventType, x.AggregateId, x.ReceivedAt))
            .ToList();
    }
    // Plan 3.4: the outbox is a global table (no tenant column, no RLS). The tenant is read from the
    // event payload ("tenantKey", as every Manufacturing event writes it); rows whose payload carries
    // no tenant are never shown to or requeued by a tenant. Malformed payloads are skipped (IS JSON).
    private const string TenantOfPayload =
        "(CASE WHEN content IS JSON OBJECT THEN coalesce(content::jsonb ->> 'tenantKey', content::jsonb ->> 'TenantKey') END)";

    private const string ListFailedSql =
        "SELECT id AS \"Id\", type AS \"Type\", occurred_on AS \"OccurredOn\", retry_count AS \"RetryCount\", error AS \"Error\" " +
        "FROM manufacturing_outbox_messages WHERE status = 'Failed' AND " + TenantOfPayload + " = @tenant " +
        "ORDER BY occurred_on DESC LIMIT @limit";

    private const string RequeueFailedSql =
        "UPDATE manufacturing_outbox_messages " +
        "SET status = 'Pending', retry_count = 0, next_attempt_at = NULL, locked_until = NULL, error = NULL " +
        "WHERE status = 'Failed' AND " + TenantOfPayload + " = @tenant AND (@all OR id = ANY(@ids))";

    public async Task<IReadOnlyList<FailedOutboxMessageDto>> GetFailedOutboxMessagesAsync(
        string tenantKey, int limit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tenantKey)) return [];
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Database.SqlQueryRaw<FailedOutboxMessageDto>(
                ListFailedSql,
                new NpgsqlParameter("tenant", tenantKey),
                new NpgsqlParameter("limit", Math.Clamp(limit, 1, 200)))
            .ToListAsync(cancellationToken);
    }

    public async Task<int> RequeueFailedOutboxMessagesAsync(
        string tenantKey, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tenantKey)) return 0;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        // Back to Pending with a fresh attempt budget and no backoff; the dispatcher picks the rows up on
        // its next cycle. Consumers deduplicate on the event id, so a requeue never doubles an effect.
        return await db.Database.ExecuteSqlRawAsync(
            RequeueFailedSql,
            [
                new NpgsqlParameter("tenant", tenantKey),
                new NpgsqlParameter("all", ids is null || ids.Count == 0),
                new NpgsqlParameter("ids", (ids ?? []).ToArray()),
            ],
            cancellationToken);
    }
}
