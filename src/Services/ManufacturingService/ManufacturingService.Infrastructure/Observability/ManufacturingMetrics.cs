using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace His.Hope.ManufacturingService.Infrastructure.Observability;

/// <summary>
/// Plan 3.2: ManufacturingService's own metrics, exported on <c>/metrics</c> by the shared
/// OpenTelemetry Prometheus exporter (meter <see cref="MeterName"/>). Prometheus names: dots become
/// underscores and counters get <c>_total</c>, e.g. <c>manufacturing_outbox_published_total</c>.
/// Tags are bounded: event type, queue, outcome, status and reason come from code, never from users.
/// </summary>
public static class ManufacturingMetrics
{
    public const string MeterName = "His.Hope.Manufacturing";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> OutboxPublished = Meter.CreateCounter<long>(
        "manufacturing.outbox.published", "{message}", "Outbox messages published to RabbitMQ and confirmed by the broker.");

    private static readonly Counter<long> OutboxPublishFailures = Meter.CreateCounter<long>(
        "manufacturing.outbox.publish_failures", "{message}", "Outbox publish attempts that failed and will be retried or dead-lettered.");

    private static readonly Counter<long> OutboxDeadLettered = Meter.CreateCounter<long>(
        "manufacturing.outbox.dead_lettered", "{message}", "Outbox messages marked Failed after the last allowed attempt.");

    private static readonly Counter<long> OutboxReclaimed = Meter.CreateCounter<long>(
        "manufacturing.outbox.reclaimed", "{message}", "Outbox messages taken over after their Processing lease expired.");

    private static readonly Counter<long> ConsumerProcessed = Meter.CreateCounter<long>(
        "manufacturing.consumer.processed", "{message}", "RabbitMQ deliveries handled and acknowledged, by queue.");

    private static readonly Counter<long> ConsumerFailed = Meter.CreateCounter<long>(
        "manufacturing.consumer.failed", "{message}", "RabbitMQ deliveries rejected to the dead-letter queue, by queue and reason.");

    private static readonly Counter<long> SignatureRequired = Meter.CreateCounter<long>(
        "manufacturing.signature.required", "{request}", "Decisions refused with 428 because an electronic signature was missing.");

    private static readonly Counter<long> SignatureFinalizeFailures = Meter.CreateCounter<long>(
        "manufacturing.signature.finalize_failures", "{signature}",
        "Electronic signatures left Pending because the second phase (Signed or Abandoned) could not be stored, by outcome.");

    private static readonly Counter<long> SignaturesReconciled = Meter.CreateCounter<long>(
        "manufacturing.signature.reconciled", "{signature}",
        "Stale Pending electronic signatures finalized by the reconciliation sweep, by resulting status.");

    private static readonly Counter<long> ConcurrencyConflicts = Meter.CreateCounter<long>(
        "manufacturing.concurrency.conflicts", "{request}", "Writes refused with 409 concurrency_conflict.");

    private static readonly ConcurrentDictionary<string, OutboxSnapshot> OutboxSnapshots = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, int> ConsumerConnected = new(StringComparer.Ordinal);

    static ManufacturingMetrics()
    {
        Meter.CreateObservableGauge(
            "manufacturing.outbox.messages",
            ObserveOutboxCounts,
            "{message}",
            "Outbox messages not yet delivered, by status (Pending, Processing, Failed). Refreshed by the dispatcher.");
        Meter.CreateObservableGauge(
            "manufacturing.outbox.oldest_pending_age",
            ObserveOldestPendingAge,
            "s",
            "Age in seconds of the oldest Pending outbox message, 0 when none. Refreshed by the dispatcher.");
        Meter.CreateObservableGauge(
            "manufacturing.consumer.connected",
            ObserveConsumers,
            "{consumer}",
            "1 while the consumer of a queue is attached to RabbitMQ, 0 otherwise.");
    }

    public static void RecordOutboxPublished(string eventType) =>
        OutboxPublished.Add(1, new KeyValuePair<string, object?>("event_type", eventType));

    public static void RecordOutboxPublishFailure(string eventType) =>
        OutboxPublishFailures.Add(1, new KeyValuePair<string, object?>("event_type", eventType));

    public static void RecordOutboxDeadLettered(string eventType) =>
        OutboxDeadLettered.Add(1, new KeyValuePair<string, object?>("event_type", eventType));

    public static void RecordOutboxReclaimed(long count)
    {
        if (count > 0)
            OutboxReclaimed.Add(count);
    }

    public static void RecordConsumerProcessed(string queue) =>
        ConsumerProcessed.Add(1, new KeyValuePair<string, object?>("queue", queue));

    public static void RecordConsumerFailed(string queue, string reason) =>
        ConsumerFailed.Add(
            1,
            new KeyValuePair<string, object?>("queue", queue),
            new KeyValuePair<string, object?>("reason", reason));

    public static void SetConsumerConnected(string queue, bool connected) =>
        ConsumerConnected[queue] = connected ? 1 : 0;

    public static void RecordSignatureRequired(string reason) =>
        SignatureRequired.Add(1, new KeyValuePair<string, object?>("reason", reason));

    /// <summary><paramref name="outcome"/> is the status the row should have reached: Signed or Abandoned.</summary>
    public static void RecordSignatureFinalizeFailure(string outcome) =>
        SignatureFinalizeFailures.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    public static void RecordSignaturesReconciled(string status, long count)
    {
        if (count > 0)
            SignaturesReconciled.Add(count, new KeyValuePair<string, object?>("status", status));
    }

    public static void RecordConcurrencyConflict(string source) =>
        ConcurrencyConflicts.Add(1, new KeyValuePair<string, object?>("source", source));

    /// <summary>Stores the latest outbox counts of one database connection (the dispatcher's view).</summary>
    public static void SetOutboxSnapshot(string connectionName, OutboxSnapshot snapshot) =>
        OutboxSnapshots[connectionName] = snapshot;

    private static IEnumerable<Measurement<long>> ObserveOutboxCounts()
    {
        if (OutboxSnapshots.IsEmpty)
            yield break;
        long pending = 0, processing = 0, failed = 0;
        foreach (var snapshot in OutboxSnapshots.Values)
        {
            pending += snapshot.Pending;
            processing += snapshot.Processing;
            failed += snapshot.Failed;
        }

        yield return new Measurement<long>(pending, new KeyValuePair<string, object?>("status", "Pending"));
        yield return new Measurement<long>(processing, new KeyValuePair<string, object?>("status", "Processing"));
        yield return new Measurement<long>(failed, new KeyValuePair<string, object?>("status", "Failed"));
    }

    private static IEnumerable<Measurement<double>> ObserveOldestPendingAge()
    {
        if (OutboxSnapshots.IsEmpty)
            yield break;
        var now = DateTime.UtcNow;
        var oldest = OutboxSnapshots.Values
            .Where(x => x.OldestPendingOccurredOn is not null)
            .Select(x => x.OldestPendingOccurredOn!.Value)
            .DefaultIfEmpty(now)
            .Min();
        yield return new Measurement<double>(Math.Max(0, (now - oldest).TotalSeconds));
    }

    private static IEnumerable<Measurement<int>> ObserveConsumers() =>
        ConsumerConnected.Select(x => new Measurement<int>(x.Value, new KeyValuePair<string, object?>("queue", x.Key)));

    public readonly record struct OutboxSnapshot(long Pending, long Processing, long Failed, DateTime? OldestPendingOccurredOn);
}
