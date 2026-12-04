using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

/// <summary>
/// Append-only record of a commercial change (price, order status, RFQ quote, buyer profile /
/// price tier). Rows are linked per tenant by a SHA-256 chain, and the table refuses UPDATE and
/// DELETE at the database level (migration AddCommerceAuditTrail).
/// </summary>
public sealed class CommerceAuditEventEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string EntityType { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string Action { get; set; } = "";
    public string Actor { get; set; } = "";
    /// <summary>JSON array of <c>{property, old, new}</c>, stored as the exact text that was hashed.</summary>
    public string Changes { get; set; } = "[]";
    public string? CorrelationId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    /// <summary>Position in the tenant's chain: 1, 2, 3, ... without gaps.</summary>
    public long ChainSequence { get; set; }
    public string? PreviousHash { get; set; }
    public string Hash { get; set; } = "";
}

/// <summary>One changed property of an audited record.</summary>
public sealed record CommerceAuditChange(string Property, object? Old, object? New);

/// <summary>
/// Who is changing commerce data on this async flow. The HTTP pipeline sets the signed-in user;
/// background work (consumers, startup seeding) is recorded as <see cref="SystemActor"/>.
/// </summary>
public static class CommerceAuditContext
{
    public const string SystemActor = "system";
    private static readonly AsyncLocal<(string Actor, string? CorrelationId)?> Current = new();

    public static string Actor => Current.Value?.Actor ?? SystemActor;
    public static string? CorrelationId => Current.Value?.CorrelationId;

    public static IDisposable Begin(string actor, string? correlationId)
    {
        var previous = Current.Value;
        Current.Value = (string.IsNullOrWhiteSpace(actor) ? SystemActor : actor.Trim(), correlationId);
        return new Restore(previous);
    }

    private sealed class Restore((string Actor, string? CorrelationId)? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}

public static class CommerceAuditChain
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string SerializeChanges(IEnumerable<CommerceAuditChange> changes) =>
        JsonSerializer.Serialize(changes.Select(change => new { property = change.Property, old = change.Old, @new = change.New }), JsonOptions);

    /// <summary>Length-prefixed fields, so optional values cannot create ambiguous concatenations.</summary>
    public static string ComputeHash(CommerceAuditEventEntity entry, string? previousHash)
    {
        var canonical = string.Join('|',
            Field(entry.Id.ToString("D")),
            Field(entry.TenantKey),
            Field(entry.EntityType),
            Field(entry.EntityId),
            Field(entry.Action),
            Field(entry.Actor),
            Field(entry.Changes),
            Field(entry.CorrelationId),
            Field(NormalizeTimestamp(entry.OccurredAt).ToString("O", CultureInfo.InvariantCulture)),
            Field(entry.ChainSequence.ToString(CultureInfo.InvariantCulture)),
            Field(previousHash));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    /// <summary>Advisory lock key of one tenant's chain, the same on every replica.</summary>
    public static long AdvisoryLockKey(string tenantKey) =>
        BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes("his-hope:commerce-audit-chain|" + tenantKey)), 0);

    /// <summary>timestamptz keeps microseconds: hash the value as it will be read back.</summary>
    public static DateTimeOffset NormalizeTimestamp(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }

    private static string Field(string? value) =>
        value is null ? "-1:" : $"{Encoding.UTF8.GetByteCount(value)}:{value}";
}

/// <summary>Appends audit rows inside the caller's transaction, so the change and its record commit together.</summary>
public static class CommerceAuditWriter
{
    /// <summary>
    /// Adds one chained audit row to <paramref name="db"/>. The caller must hold an open
    /// transaction and call SaveChanges; the per-tenant advisory lock taken here is held until
    /// that transaction ends, which keeps the chain sequence gap-free across replicas.
    /// </summary>
    public static async Task AppendAsync(
        CommerceDbContext db,
        string tenantKey,
        string entityType,
        string entityId,
        string action,
        IReadOnlyCollection<CommerceAuditChange> changes,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Commerce audit rows must be written inside the change's transaction.");

        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0})", [CommerceAuditChain.AdvisoryLockKey(tenantKey)], cancellationToken);

        // Rows added earlier in this same unit of work are not in the database yet.
        var pending = db.ChangeTracker.Entries<CommerceAuditEventEntity>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.TenantKey == tenantKey)
            .Select(entry => entry.Entity)
            .OrderByDescending(entity => entity.ChainSequence)
            .FirstOrDefault();
        var last = pending ?? await db.AuditEvents.AsNoTracking()
            .Where(item => item.TenantKey == tenantKey)
            .OrderByDescending(item => item.ChainSequence)
            .FirstOrDefaultAsync(cancellationToken);

        var entry = new CommerceAuditEventEntity
        {
            Id = Guid.NewGuid(),
            TenantKey = tenantKey,
            EntityType = entityType,
            EntityId = entityId,
            Action = action,
            Actor = CommerceAuditContext.Actor,
            CorrelationId = CommerceAuditContext.CorrelationId,
            Changes = CommerceAuditChain.SerializeChanges(changes),
            OccurredAt = CommerceAuditChain.NormalizeTimestamp(DateTimeOffset.UtcNow),
            ChainSequence = (last?.ChainSequence ?? 0) + 1,
            PreviousHash = last?.Hash,
        };
        entry.Hash = CommerceAuditChain.ComputeHash(entry, entry.PreviousHash);
        db.AuditEvents.Add(entry);
    }

    /// <summary>Property-by-property difference of two value sets (only changed properties).</summary>
    public static IReadOnlyCollection<CommerceAuditChange> Diff(
        IReadOnlyDictionary<string, object?>? before,
        IReadOnlyDictionary<string, object?> after)
    {
        var changes = new List<CommerceAuditChange>();
        foreach (var (property, value) in after)
        {
            object? old = null;
            if (before is not null && before.TryGetValue(property, out old) && Equals(Normalize(old), Normalize(value)))
                continue;
            if (before is null && value is null)
                continue;
            changes.Add(new CommerceAuditChange(property, old, value));
        }
        return changes;
    }

    private static object? Normalize(object? value) => value switch
    {
        string[] array => string.Join('\u001f', array),
        // numeric(18,4) reads back as 125000.0000: compare decimals by value, not by scale.
        decimal number => number,
        _ => value,
    };
}

/// <summary>Result of re-computing one tenant's audit chain.</summary>
public sealed record CommerceAuditVerification(bool Valid, long Checked, long? BrokenAtSequence, string? Reason);

public sealed record CommerceAuditEventView(
    Guid Id,
    string EntityType,
    string EntityId,
    string Action,
    string Actor,
    JsonElement Changes,
    string? CorrelationId,
    DateTimeOffset OccurredAt,
    long ChainSequence);

public sealed class CommerceAuditReader(IDbContextFactory<CommerceDbContext> dbFactory)
{
    public async Task<(IReadOnlyList<CommerceAuditEventView> Items, int Total)> ListAsync(
        string tenantKey,
        string? entityType,
        string? entityId,
        string? actor,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.AuditEvents.AsNoTracking().Where(item => item.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(item => item.EntityType == entityType.Trim());
        if (!string.IsNullOrWhiteSpace(entityId)) query = query.Where(item => item.EntityId == entityId.Trim());
        if (!string.IsNullOrWhiteSpace(actor)) query = query.Where(item => item.Actor == actor.Trim());
        if (from is { } since) query = query.Where(item => item.OccurredAt >= since);
        if (to is { } until) query = query.Where(item => item.OccurredAt <= until);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(item => item.ChainSequence)
            .Skip((Math.Max(page, 1) - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return (rows.Select(row => new CommerceAuditEventView(
            row.Id, row.EntityType, row.EntityId, row.Action, row.Actor,
            JsonDocument.Parse(row.Changes).RootElement.Clone(), row.CorrelationId, row.OccurredAt, row.ChainSequence)).ToArray(), total);
    }

    public async Task<CommerceAuditVerification> VerifyAsync(string tenantKey, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        long expected = 1;
        string? previous = null;
        await foreach (var row in db.AuditEvents.AsNoTracking()
                           .Where(item => item.TenantKey == tenantKey)
                           .OrderBy(item => item.ChainSequence)
                           .AsAsyncEnumerable()
                           .WithCancellation(cancellationToken))
        {
            if (row.ChainSequence != expected)
                return new(false, expected - 1, row.ChainSequence, "sequence_gap");
            if (!string.Equals(row.PreviousHash, previous, StringComparison.Ordinal))
                return new(false, expected - 1, row.ChainSequence, "previous_hash_mismatch");
            if (!string.Equals(CommerceAuditChain.ComputeHash(row, row.PreviousHash), row.Hash, StringComparison.Ordinal))
                return new(false, expected - 1, row.ChainSequence, "hash_mismatch");
            previous = row.Hash;
            expected++;
        }
        return new(true, expected - 1, null, null);
    }
}
