using System.Diagnostics.Metrics;

namespace His.Hope.CommerceService.Infrastructure.Observability;

/// <summary>
/// Business metrics of the buyer commerce flow, exported by the OpenTelemetry Prometheus exporter
/// (meter <see cref="MeterName"/>; dots become underscores and counters end in <c>_total</c>).
/// </summary>
public static class CommerceMetrics
{
    public const string MeterName = "His.Hope.Commerce";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> OrdersPlaced = Meter.CreateCounter<long>(
        "commerce.orders.placed", description: "Orders accepted from buyers.");
    private static readonly Counter<long> OrderReplays = Meter.CreateCounter<long>(
        "commerce.orders.idempotent_replays", description: "Checkout retries answered with the order already placed.");
    private static readonly Counter<long> OrdersRejected = Meter.CreateCounter<long>(
        "commerce.orders.rejected", description: "Checkouts refused before an order was placed, by reason.");
    private static readonly Counter<long> OrderStatusChanges = Meter.CreateCounter<long>(
        "commerce.orders.status_changes", description: "Operator order status changes, by new status.");
    private static readonly Histogram<double> OrderValue = Meter.CreateHistogram<double>(
        "commerce.orders.value", unit: "{currency_unit}", description: "Order totals, in the order currency.");
    private static readonly Counter<long> AllocationResults = Meter.CreateCounter<long>(
        "commerce.orders.allocation_results", description: "Manufacturing allocation answers, by status and reason.");
    private static readonly Counter<long> RfqsSubmitted = Meter.CreateCounter<long>(
        "commerce.rfqs.submitted", description: "RFQs submitted by buyers.");
    private static readonly Counter<long> RfqsResponded = Meter.CreateCounter<long>(
        "commerce.rfqs.responded", description: "Operator RFQ answers, by status.");
    private static readonly Counter<long> SecurityDenials = Meter.CreateCounter<long>(
        "commerce.security.denials", description: "Requests refused by the commerce security middleware, by reason.");

    public static void RecordOrderPlaced(string currency, decimal total)
    {
        var tag = new KeyValuePair<string, object?>("currency", currency);
        OrdersPlaced.Add(1, tag);
        OrderValue.Record((double)total, tag);
    }

    public static void RecordOrderReplay() => OrderReplays.Add(1);

    public static void RecordOrderRejected(string reason) =>
        OrdersRejected.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public static void RecordOrderStatusChanged(string status) =>
        OrderStatusChanges.Add(1, new KeyValuePair<string, object?>("status", status));

    public static void RecordAllocationResult(string status, string? reason) =>
        AllocationResults.Add(1,
            new KeyValuePair<string, object?>("status", status),
            new KeyValuePair<string, object?>("reason", reason ?? "none"));

    public static void RecordRfqSubmitted() => RfqsSubmitted.Add(1);

    public static void RecordRfqResponded(string status) =>
        RfqsResponded.Add(1, new KeyValuePair<string, object?>("status", status));

    public static void RecordSecurityDenial(string reason) =>
        SecurityDenials.Add(1, new KeyValuePair<string, object?>("reason", reason));
}
