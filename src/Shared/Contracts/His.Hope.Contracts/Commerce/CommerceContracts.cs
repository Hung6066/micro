namespace His.Hope.Contracts.Commerce;

/// <summary>
/// Stable transport names for the Commerce to Manufacturing integration.
/// Consumer queue names remain owned by the consuming service.
/// </summary>
public static class CommerceMessagingContract
{
    public const string ManufacturingExchange = "his-hope.manufacturing";
    public const string OrderPlacedRoutingKey = "Commerce.OrderPlaced.v1";

    /// <summary>Commerce → Manufacturing: an operator cancelled the order; release its stock.</summary>
    public const string OrderCancelledRoutingKey = "Commerce.OrderCancelled.v1";

    /// <summary>Manufacturing → Commerce: the product master (SKU, name, base UOM, active) changed.</summary>
    public const string ProductChangedRoutingKey = "Manufacturing.ProductChanged.v1";

    /// <summary>Manufacturing → Commerce: outcome of reserving stock for a commerce order.</summary>
    public const string OrderAllocationResultRoutingKey = "Manufacturing.CommerceOrderAllocation.v1";
}

/// <summary>
/// Stable cross-service fact emitted after a commerce order is accepted.
/// The event is intentionally transport-neutral; Commerce persistence/outbox
/// is responsible for publishing it and Manufacturing consumes it idempotently.
/// </summary>
public sealed record CommerceOrderPlacedV1(
    Guid EventId,
    int SchemaVersion,
    DateTimeOffset OccurredAt,
    Guid OrderId,
    string TenantKey,
    string BuyerUserId,
    decimal TotalAmount,
    IReadOnlyList<CommerceOrderLineV1> Lines,
    string? CorrelationId = null,
    string? CausationId = null,
    string? Currency = null);

/// <summary>
/// Emitted, in the same transaction as the status change, when a commerce order is cancelled.
/// Manufacturing releases every reservation it holds for the order, and refuses to allocate an
/// order whose cancellation it has already seen (the events can arrive in either order).
/// </summary>
public sealed record CommerceOrderCancelledV1(
    Guid EventId,
    int SchemaVersion,
    DateTimeOffset OccurredAt,
    Guid OrderId,
    string TenantKey,
    string? CancelledBy = null,
    string? CorrelationId = null);

/// <param name="Uom">
/// Unit the buyer ordered in (a Manufacturing UOM code, e.g. "bag"). Manufacturing converts it to the
/// product's base UOM before reserving lots. Null on events from before the field existed: the
/// quantity is then taken as already being in the lot UOM.
/// </param>
public sealed record CommerceOrderLineV1(
    string ProductId,
    string Sku,
    decimal Quantity,
    decimal UnitPrice,
    string? Uom = null);

/// <summary>
/// Product master fact owned by Manufacturing. Commerce keeps a read-only mirror so it only sells
/// SKUs the factory knows, in units the factory can convert, and hides products the factory retires.
/// </summary>
public sealed record ManufacturingProductChangedV1(
    Guid EventId,
    int SchemaVersion,
    DateTimeOffset OccurredAt,
    string TenantKey,
    Guid ProductId,
    string Sku,
    string Name,
    string BaseUomCode,
    bool Active);

public static class CommerceOrderAllocationStatuses
{
    public const string Allocated = "allocated";
    public const string Rejected = "rejected";
}

/// <summary>
/// Manufacturing's answer to <see cref="CommerceOrderPlacedV1"/>: stock reserved for every line, or
/// nothing reserved and a reason (insufficient_atp, product_not_found, uom_conversion_missing, ...).
/// </summary>
public sealed record ManufacturingOrderAllocationResultV1(
    Guid EventId,
    int SchemaVersion,
    DateTimeOffset OccurredAt,
    string TenantKey,
    Guid OrderId,
    string Status,
    string? Reason,
    string? FailedSku,
    IReadOnlyList<ManufacturingOrderAllocationLineV1> Lines,
    string? CorrelationId = null,
    string? CausationId = null);

public sealed record ManufacturingOrderAllocationLineV1(
    string Sku,
    decimal OrderedQuantity,
    string? OrderedUom,
    decimal BaseQuantity,
    string? BaseUom);
