using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.Infrastructure.Audit;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Infrastructure.Services;

/// <summary>How dead-lettered audit entries are put back into <c>audit_logs</c>.</summary>
public enum AuditDeadLetterReplayMode
{
    /// <summary>
    /// The writer's in-process loop pops entries and re-queues them (unchanged default). Not
    /// idempotent and not coordinated across replicas.
    /// </summary>
    Legacy,

    /// <summary>
    /// <see cref="AuditDeadLetterReplayService"/>: Redis-locked, idempotent by audit id, removes
    /// an entry only after it is in the database.
    /// </summary>
    Worker,

    /// <summary>Nothing replays (entries expire with their Redis list).</summary>
    Off
}

/// <summary>
/// The Redis dead-letter queue of the database audit writer: one list per UTC day
/// (<c>his_hope:audit_dlq:yyyy-MM-dd</c>, 7-day TTL refreshed on every push). An item is the
/// <see cref="PhiAuditEntry"/> JSON plus <c>AuditLogId</c>, the id the writer used for the row:
/// replay inserts with that id, so an entry whose first insert did commit (an ambiguous
/// failure) is recognised and not inserted twice. Items written before this field existed get
/// a stable id derived from their exact JSON.
/// </summary>
public static class AuditDeadLetterQueue
{
    public const string KeyPrefix = "his_hope:audit_dlq:";
    public const string PoisonKey = "his_hope:audit_dlq_poison";
    public const string AuditLogIdProperty = "AuditLogId";
    public const string ReplayModeKey = "Audit:DeadLetter:ReplayMode";

    /// <summary>Lists live 7 days after their last push; 8 covers a list pushed to just before midnight.</summary>
    public const int DefaultRetentionDays = 8;

    private static readonly Meter Meter = new("His.Hope.Identity.Audit");
    private static long _totalSize;

    static AuditDeadLetterQueue()
    {
        Meter.CreateObservableGauge(
            "audit_dlq_total_size",
            () => Interlocked.Read(ref _totalSize),
            description: "Dead-letter queue size across all retained days");
    }

    public static string Key(DateTime utcDay) => $"{KeyPrefix}{utcDay:yyyy-MM-dd}";

    /// <summary>Today's list first, then the older retained days.</summary>
    public static IReadOnlyList<string> RetainedKeys(DateTime utcNow, int retentionDays = DefaultRetentionDays) =>
        Enumerable.Range(0, Math.Clamp(retentionDays, 1, 31))
            .Select(day => Key(utcNow.Date.AddDays(-day)))
            .ToArray();

    public static AuditDeadLetterReplayMode ResolveReplayMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return AuditDeadLetterReplayMode.Legacy;
        return Enum.TryParse<AuditDeadLetterReplayMode>(value.Trim(), ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : throw new InvalidOperationException($"{ReplayModeKey} must be Legacy, Worker or Off.");
    }

    public static string Serialize(PhiAuditEntry entry, Guid auditLogId)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var node = JsonSerializer.SerializeToNode(entry)!.AsObject();
        // Extra property: an image that only knows PhiAuditEntry still deserializes the item.
        node[AuditLogIdProperty] = auditLogId.ToString("D");
        return node.ToJsonString();
    }

    public static bool TryParse(string? json, out PhiAuditEntry entry, out Guid auditLogId)
    {
        entry = null!;
        auditLogId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            if (JsonSerializer.Deserialize<PhiAuditEntry>(json) is not { } parsed)
                return false;
            entry = parsed;
            var node = JsonNode.Parse(json) as JsonObject;
            auditLogId = node?[AuditLogIdProperty]?.GetValue<string>() is { } raw && Guid.TryParse(raw, out var id) && id != Guid.Empty
                ? id
                : DeriveLegacyId(json);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    /// <summary>Stable id for an item without <c>AuditLogId</c>: the same JSON always maps to the same row.</summary>
    public static Guid DeriveLegacyId(string json)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80); // version nibble: "custom" (8), not a random v4
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>The single mapping of a PHI audit entry to an <c>audit_logs</c> row (column limits included).</summary>
    public static AuditLog ToAuditLog(PhiAuditEntry entry, Guid auditLogId) => new()
    {
        Id = auditLogId,
        // Column limits of audit_logs: an oversized value must not cost the record.
        UserId = DatabaseAuditService.Fit(entry.UserId, 100) ?? string.Empty,
        UserName = null,
        Action = DatabaseAuditService.Fit(entry.Action, 50) ?? string.Empty,
        ResourceType = DatabaseAuditService.Fit(entry.ResourceType, 100) ?? string.Empty,
        ResourceId = DatabaseAuditService.Fit(entry.ResourceId, 100),
        Details = DatabaseAuditService.Fit($"{entry.HttpMethod} {entry.Path}", 2000),
        IpAddress = DatabaseAuditService.Fit(entry.ClientIp, 50),
        UserAgent = DatabaseAuditService.Fit(entry.UserAgent, 500),
        Timestamp = entry.Timestamp
    };

    /// <summary>Length of every retained list; also refreshes the <c>audit_dlq_total_size</c> gauge.</summary>
    public static async Task<long> TotalSizeAsync(IDatabase database, DateTime utcNow, int retentionDays = DefaultRetentionDays)
    {
        ArgumentNullException.ThrowIfNull(database);
        long total = 0;
        foreach (var key in RetainedKeys(utcNow, retentionDays))
            total += await database.ListLengthAsync(key);
        Interlocked.Exchange(ref _totalSize, total);
        return total;
    }
}
