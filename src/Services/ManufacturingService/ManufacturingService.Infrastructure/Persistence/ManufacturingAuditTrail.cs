using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using His.Hope.Contracts.Pagination;
using His.Hope.ManufacturingService.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

/// <summary>
/// Append-only Manufacturing audit row. Rows written before plan 2.2 have null
/// <see cref="Changes"/>, <see cref="ChainSequence"/>, <see cref="PreviousHash"/> and
/// <see cref="Hash"/>; they predate the chain and are not verified.
/// </summary>
public sealed class ManufacturingAuditEventEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public string Action { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Details { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>JSON array of <c>{property, old, new}</c>, stored as the exact text that was hashed.</summary>
    public string? Changes { get; set; }

    /// <summary>Position in the tenant's chain: 1, 2, 3, ... without gaps.</summary>
    public long? ChainSequence { get; set; }

    public string? PreviousHash { get; set; }
    public string? Hash { get; set; }
}

/// <summary>
/// Plan 2.2 (Part 11 / Annex 11 style audit trail): canonical form, SHA-256 link and the
/// per-tenant advisory lock key of the Manufacturing audit chain. Mirrors IdentityService
/// <c>AuditLogIntegrity</c>: length-prefixed fields, so optional values cannot create
/// ambiguous concatenations, and timestamps hashed at PostgreSQL (microsecond) precision.
/// </summary>
public static class ManufacturingAuditChain
{
    /// <summary>Values whose JSON is larger than this are stored as a SHA-256 marker.</summary>
    public const int MaxInlineValueBytes = 4096;

    public static string ComputeHash(ManufacturingAuditEventEntity entry, string? previousHash)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var canonical = string.Join('|',
            Field(entry.Id.ToString("D")),
            Field(entry.TenantKey),
            Field(entry.EntityType),
            Field(entry.EntityId.ToString("D")),
            Field(entry.Action),
            Field(entry.Actor),
            Field(entry.Details),
            Field(entry.Changes),
            Field(NormalizeTimestamp(entry.OccurredAt).ToString("O", CultureInfo.InvariantCulture)),
            Field(entry.ChainSequence?.ToString(CultureInfo.InvariantCulture)),
            Field(previousHash));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    /// <summary>
    /// Advisory lock key of one tenant's chain (first 8 bytes of a SHA-256), the same on
    /// every replica. Distinct from IdentityService's fixed key by the scheme prefix.
    /// </summary>
    public static long AdvisoryLockKey(string tenantKey)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes("his-hope:manufacturing-audit-chain|" + tenantKey));
        return BitConverter.ToInt64(digest, 0);
    }

    /// <summary>timestamptz keeps microseconds: hash the value as it will be read back.</summary>
    public static DateTimeOffset NormalizeTimestamp(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }

    /// <summary>
    /// Old/new values of the scalar properties an entry changes, as a JSON array, or null when
    /// nothing changed. Added rows list their non-null values, modified rows the properties
    /// whose value really changed, deleted rows their last values.
    /// </summary>
    public static string? BuildChanges(EntityEntry entry, EntityState state)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var count = 0;
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var property in entry.Properties)
            {
                var name = property.Metadata.Name;
                // RowVersion (xmin, plan 2.6) is a database-assigned concurrency token, not record content.
                if (string.Equals(name, "UpdatedAt", StringComparison.Ordinal) || property.IsTemporary ||
                    string.Equals(name, "RowVersion", StringComparison.Ordinal))
                    continue;

                object? oldValue;
                object? newValue;
                switch (state)
                {
                    case EntityState.Added:
                        oldValue = null;
                        newValue = property.CurrentValue;
                        if (newValue is null)
                            continue;
                        break;
                    case EntityState.Modified:
                        if (!property.IsModified)
                            continue;
                        oldValue = property.OriginalValue;
                        newValue = property.CurrentValue;
                        var comparer = property.Metadata.GetValueComparer();
                        if (comparer.Equals(oldValue, newValue))
                            continue;
                        break;
                    case EntityState.Deleted:
                        oldValue = property.OriginalValue;
                        newValue = null;
                        if (oldValue is null)
                            continue;
                        break;
                    default:
                        continue;
                }

                writer.WriteStartObject();
                writer.WriteString("property", name);
                writer.WritePropertyName("old");
                WriteValue(writer, oldValue);
                writer.WritePropertyName("new");
                WriteValue(writer, newValue);
                writer.WriteEndObject();
                count++;
            }

            writer.WriteEndArray();
        }

        return count == 0 ? null : Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        byte[] json;
        try
        {
            json = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType());
        }
        catch (Exception exception) when (exception is NotSupportedException or JsonException or InvalidOperationException)
        {
            // A CLR type System.Text.Json cannot write (cycles, unsupported members): keep its text form.
            json = JsonSerializer.SerializeToUtf8Bytes(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
        }

        if (json.Length > MaxInlineValueBytes)
        {
            writer.WriteStartObject();
            writer.WriteBoolean("omitted", true);
            writer.WriteNumber("bytes", json.Length);
            writer.WriteString("sha256", Convert.ToHexString(SHA256.HashData(json)).ToLowerInvariant());
            writer.WriteEndObject();
            return;
        }

        writer.WriteRawValue(json, skipInputValidation: true);
    }

    private static string Field(string? value) => value is null ? "-1:" : $"{value.Length}:{value}";
}

/// <summary>
/// Serializes writers of one tenant's audit chain across replicas: before a unit of work that
/// can append audit rows is saved, it takes a PostgreSQL advisory lock per tenant (sorted, so two
/// tenants never deadlock). Inside an explicit transaction the lock is transaction-scoped;
/// otherwise a session lock is held around the save and released in <c>finally</c>, like
/// IdentityService's audit-log chain. <see cref="ManufacturingAuditSaveChangesInterceptor"/>
/// then reads the chain head and links the new rows while the lock is held.
/// </summary>
public sealed partial class ManufacturingDbContext
{
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var lockKeys = AuditChainLockKeys();
        if (lockKeys.Length == 0)
            return base.SaveChanges(acceptAllChangesOnSuccess);

        var sessionLock = AcquireAuditChainLocks(lockKeys);
        try
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        finally
        {
            if (sessionLock)
                ReleaseAuditChainLocks(lockKeys);
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var lockKeys = AuditChainLockKeys();
        if (lockKeys.Length == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        var sessionLock = await AcquireAuditChainLocksAsync(lockKeys, cancellationToken);
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        finally
        {
            if (sessionLock)
                await ReleaseAuditChainLocksAsync(lockKeys);
        }
    }

    /// <summary>
    /// Tenants whose chain this save can extend: audit rows added directly, plus every
    /// tenant-scoped row the interceptor will audit (added, modified or deleted).
    /// </summary>
    private long[] AuditChainLockKeys()
    {
        if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true)
            return [];

        var tenants = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted) ||
                entry.Metadata.FindProperty(nameof(ManufacturingAuditEventEntity.TenantKey)) is null)
                continue;
            if (entry.Entity is ManufacturingAuditEventEntity && entry.State != EntityState.Added)
                continue;
            if (entry.Property(nameof(ManufacturingAuditEventEntity.TenantKey)).CurrentValue is string tenant &&
                !string.IsNullOrWhiteSpace(tenant))
                tenants.Add(tenant.Trim());
        }

        return tenants.Select(ManufacturingAuditChain.AdvisoryLockKey).Distinct().Order().ToArray();
    }

    private bool AcquireAuditChainLocks(long[] keys)
    {
        if (Database.CurrentTransaction is not null)
        {
            foreach (var key in keys)
                Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock({0})", key);
            return false;
        }

        Database.OpenConnection();
        var acquired = new List<long>();
        try
        {
            foreach (var key in keys)
            {
                Database.ExecuteSqlRaw("SELECT pg_advisory_lock({0})", key);
                acquired.Add(key);
            }
            return true;
        }
        catch
        {
            ReleaseAuditChainLocks(acquired);
            throw;
        }
    }

    private async Task<bool> AcquireAuditChainLocksAsync(long[] keys, CancellationToken cancellationToken)
    {
        if (Database.CurrentTransaction is not null)
        {
            foreach (var key in keys)
                await Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [key], cancellationToken);
            return false;
        }

        await Database.OpenConnectionAsync(cancellationToken);
        var acquired = new List<long>();
        try
        {
            foreach (var key in keys)
            {
                await Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock({0})", [key], cancellationToken);
                acquired.Add(key);
            }
            return true;
        }
        catch
        {
            await ReleaseAuditChainLocksAsync(acquired);
            throw;
        }
    }

    private void ReleaseAuditChainLocks(IReadOnlyList<long> keys)
    {
        try
        {
            foreach (var key in keys)
                Database.ExecuteSqlRaw("SELECT pg_advisory_unlock({0})", key);
        }
        finally
        {
            Database.CloseConnection();
        }
    }

    private async Task ReleaseAuditChainLocksAsync(IReadOnlyList<long> keys)
    {
        try
        {
            // Not cancellable: a cancelled request must still give the lock back.
            foreach (var key in keys)
                await Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock({0})", [key], CancellationToken.None);
        }
        finally
        {
            await Database.CloseConnectionAsync();
        }
    }

    /// <summary>
    /// Links the audit rows added in this save into their tenant chains. Runs from the audit
    /// interceptor after it appended its rows, while <see cref="SaveChanges(bool)"/> holds the
    /// tenant locks, so the head read here is the real head on every replica.
    /// </summary>
    internal void LinkAddedAuditEvents()
    {
        foreach (var group in AddedAuditEventsByTenant())
        {
            var head = AuditEvents.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.TenantKey == group.Key && x.ChainSequence != null)
                .OrderByDescending(x => x.ChainSequence)
                .Select(x => new { x.ChainSequence, x.Hash })
                .FirstOrDefault();
            Link(group, head?.ChainSequence ?? 0, head?.Hash);
        }
    }

    internal async Task LinkAddedAuditEventsAsync(CancellationToken cancellationToken)
    {
        foreach (var group in AddedAuditEventsByTenant())
        {
            var head = await AuditEvents.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.TenantKey == group.Key && x.ChainSequence != null)
                .OrderByDescending(x => x.ChainSequence)
                .Select(x => new { x.ChainSequence, x.Hash })
                .FirstOrDefaultAsync(cancellationToken);
            Link(group, head?.ChainSequence ?? 0, head?.Hash);
        }
    }

    private IEnumerable<IGrouping<string, ManufacturingAuditEventEntity>> AddedAuditEventsByTenant()
    {
        var added = ChangeTracker.Entries<ManufacturingAuditEventEntity>()
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity)
            .ToList();
        foreach (var audit in added)
        {
            audit.TenantKey = audit.TenantKey.Trim();
            audit.OccurredAt = ManufacturingAuditChain.NormalizeTimestamp(audit.OccurredAt);
        }

        return added
            .OrderBy(audit => audit.OccurredAt)
            .ThenBy(audit => audit.Id)
            .GroupBy(audit => audit.TenantKey, StringComparer.Ordinal)
            .ToList();
    }

    private static void Link(IEnumerable<ManufacturingAuditEventEntity> rows, long headSequence, string? headHash)
    {
        var sequence = headSequence;
        var previous = headHash;
        foreach (var audit in rows)
        {
            audit.ChainSequence = ++sequence;
            audit.PreviousHash = previous;
            audit.Hash = ManufacturingAuditChain.ComputeHash(audit, previous);
            previous = audit.Hash;
        }
    }
}

public sealed class ManufacturingAuditTrailStore(IDbContextFactory<ManufacturingDbContext> dbFactory) : IManufacturingAuditTrailStore
{
    public const int MaxPageSize = 200;
    private const int VerifyBatchSize = 1000;

    /// <summary>Entity type of plan 2.4 export rows; the entity id is a fresh id per export.</summary>
    public const string ExportEntityType = "ManufacturingExport";
    public const string ExportAction = "Export";

    public async Task<Guid> RecordExportAsync(string tenantKey, string actor, ManufacturingExportAuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentNullException.ThrowIfNull(entry);
        var details = JsonSerializer.Serialize(new
        {
            list = entry.List,
            format = entry.Format,
            filters = entry.Filters.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value),
            rows = entry.RowCount,
            truncated = entry.Truncated,
        });
        var audit = new ManufacturingAuditEventEntity
        {
            Id = Guid.NewGuid(),
            TenantKey = tenantKey.Trim(),
            EntityType = ExportEntityType,
            EntityId = Guid.NewGuid(),
            Action = ExportAction,
            Actor = actor.Trim(),
            Details = details,
            OccurredAt = DateTimeOffset.UtcNow,
        };
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.AuditEvents.Add(audit);
        // The context's save takes the tenant's chain lock and the interceptor links the row.
        await db.SaveChangesAsync(cancellationToken);
        return audit.Id;
    }

    public async Task<PagedResult<ManufacturingAuditEventDto>> GetAuditEventsAsync(string tenantKey, ManufacturingAuditEventQuery query, CancellationToken cancellationToken)
    {
        var page = Math.Clamp(query.Page, 1, PaginationDefaults.MaxPageNumber);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = db.AuditEvents.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (!string.IsNullOrWhiteSpace(query.EntityType))
            rows = rows.Where(x => x.EntityType == query.EntityType.Trim());
        if (query.EntityId is { } entityId)
            rows = rows.Where(x => x.EntityId == entityId);
        if (!string.IsNullOrWhiteSpace(query.Actor))
            rows = rows.Where(x => x.Actor == query.Actor.Trim());
        if (query.From is { } from)
            rows = rows.Where(x => x.OccurredAt >= from);
        if (query.To is { } to)
            rows = rows.Where(x => x.OccurredAt <= to);

        var total = await rows.CountAsync(cancellationToken);
        var items = await rows
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.ChainSequence)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new PagedResult<ManufacturingAuditEventDto>(items.Select(ToDto).ToList(), total, page, pageSize);
    }

    /// <summary>
    /// Recomputes the tenant's chain in sequence order. Within <paramref name="from"/>/<paramref name="to"/>
    /// the first row is anchored to its predecessor (which must exist unless it is row 1), so a
    /// deleted, re-ordered or edited row is reported. Rows written before the chain are skipped.
    /// Deleting the newest rows cannot be detected from the table alone.
    /// </summary>
    public async Task<ManufacturingAuditChainVerificationDto> VerifyChainAsync(string tenantKey, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var chained = db.AuditEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.ChainSequence != null);
        if (from is { } fromValue)
            chained = chained.Where(x => x.OccurredAt >= fromValue);
        if (to is { } toValue)
            chained = chained.Where(x => x.OccurredAt <= toValue);

        var firstSequence = await chained.MinAsync(x => x.ChainSequence, cancellationToken);
        if (firstSequence is null)
            return new ManufacturingAuditChainVerificationDto(true, 0, null, null);
        var lastSequence = (await chained.MaxAsync(x => x.ChainSequence, cancellationToken))!.Value;

        long previousSequence = firstSequence.Value - 1;
        string? previousHash = null;
        if (previousSequence > 0)
        {
            var anchor = await db.AuditEvents.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.TenantKey == tenantKey && x.ChainSequence == previousSequence)
                .Select(x => new { x.Hash })
                .FirstOrDefaultAsync(cancellationToken);
            if (anchor is null)
            {
                var firstId = await chained.Where(x => x.ChainSequence == firstSequence).Select(x => x.Id).FirstAsync(cancellationToken);
                return new ManufacturingAuditChainVerificationDto(false, 0, firstId, "missing-predecessor");
            }
            previousHash = anchor.Hash;
        }

        // Walk the whole sequence range (not just rows inside from/to), so a row whose
        // timestamp was moved out of the window still breaks the chain.
        var range = db.AuditEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.ChainSequence != null && x.ChainSequence <= lastSequence);
        var checkedCount = 0;
        while (true)
        {
            var afterSequence = previousSequence;
            var batch = await range
                .Where(x => x.ChainSequence > afterSequence)
                .OrderBy(x => x.ChainSequence)
                .Take(VerifyBatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                break;

            foreach (var row in batch)
            {
                var reason = row.ChainSequence != previousSequence + 1 ? "sequence-gap"
                    : !string.Equals(row.PreviousHash, previousHash, StringComparison.Ordinal) ? "previous-hash-mismatch"
                    : string.IsNullOrWhiteSpace(row.Hash) ? "missing-hash"
                    : !FixedTimeEquals(row.Hash, ManufacturingAuditChain.ComputeHash(row, previousHash)) ? "hash-mismatch"
                    : null;
                if (reason is not null)
                    return new ManufacturingAuditChainVerificationDto(false, checkedCount, row.Id, reason);

                checkedCount++;
                previousSequence = row.ChainSequence!.Value;
                previousHash = row.Hash;
            }
        }

        return new ManufacturingAuditChainVerificationDto(true, checkedCount, null, null);
    }

    private static bool FixedTimeEquals(string actual, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected));

    private static ManufacturingAuditEventDto ToDto(ManufacturingAuditEventEntity x) => new(
        x.Id, x.Actor, x.OccurredAt, x.EntityType, x.EntityId, x.Action, x.Details,
        ParseChanges(x.Changes), x.ChainSequence, x.PreviousHash, x.Hash);

    private static IReadOnlyList<ManufacturingAuditChangeDto> ParseChanges(string? changes)
    {
        if (string.IsNullOrWhiteSpace(changes))
            return [];

        using var document = JsonDocument.Parse(changes);
        var result = new List<ManufacturingAuditChangeDto>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            result.Add(new ManufacturingAuditChangeDto(
                item.GetProperty("property").GetString() ?? "",
                Value(item, "old"),
                Value(item, "new")));
        }
        return result;
    }

    private static JsonElement? Value(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.Clone() : null;
}
