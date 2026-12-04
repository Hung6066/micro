namespace His.Hope.Contracts.Manufacturing;

/// <summary>
/// Recall report for one lot (ISO 22000 / FSSC 22000 / BRCGS traceability): the lot itself, one step
/// back (what went into it and who supplied it), one step forward (what it went into), the commerce
/// orders its stock (or stock made from it) was allocated to, and totals. Built on the recall-impact
/// walk, which supplies <see cref="DownstreamImpact"/>. <see cref="Shipments"/> lists what was actually
/// delivered to customers (from Commerce.OrderShipped.v1), as opposed to only allocated.
/// </summary>
public sealed record RecallReportDto(
    string TenantKey,
    RecallReportLotDto Lot,
    RecallReportBackwardDto OneStepBack,
    RecallReportForwardDto OneStepForward,
    IReadOnlyList<RecallReportCustomerOrderDto> CustomerOrders,
    IReadOnlyList<RecallImpactLotDto> DownstreamImpact,
    RecallReportTotalsDto Totals,
    DateTimeOffset GeneratedAt,
    string GeneratedBy,
    IReadOnlyList<RecallReportShipmentDto>? Shipments = null);

public sealed record RecallReportLotDto(
    Guid LotId,
    string Sku,
    string LotCode,
    string LotType,
    string Disposition,
    string QualityStatus,
    decimal QuantityOnHand,
    string Uom,
    DateOnly? ManufacturedOn,
    DateOnly? BestBefore,
    DateTimeOffset? ReceivedAt,
    string? SourceLotCode);

/// <summary>One step back: the run that produced the lot, the lots consumed by it, and the supplier receipts.</summary>
public sealed record RecallReportBackwardDto(
    IReadOnlyList<RecallReportProductionRunDto> ProducedBy,
    IReadOnlyList<RecallReportInputLotDto> InputLots,
    IReadOnlyList<RecallReportSupplierReceiptDto> SupplierReceipts);

/// <summary>A transformation (and, when it was a production batch, its batch and order) that produced a lot.</summary>
public sealed record RecallReportProductionRunDto(
    Guid TransformationId,
    string ProcessStep,
    Guid OutputLotId,
    decimal InputQuantity,
    decimal OutputQuantity,
    Guid? ProductionBatchId,
    string? BatchNumber,
    string? BatchStatus,
    Guid? ProductionOrderId,
    string? ProductionOrderNumber,
    DateTimeOffset OccurredAt);

public sealed record RecallReportInputLotDto(
    Guid LotId,
    string Sku,
    string LotCode,
    string LotType,
    string Disposition,
    decimal QuantityUsed,
    string Uom,
    Guid TransformationId,
    string? BatchNumber);

/// <summary>Goods receipt against a purchase order, for the starting lot or one of its input lots.</summary>
public sealed record RecallReportSupplierReceiptDto(
    Guid LotId,
    string LotCode,
    Guid ReceiptId,
    string ReceiptNumber,
    DateTimeOffset ReceivedAt,
    decimal Quantity,
    decimal AcceptedQuantity,
    string Uom,
    string SupplierLotCode,
    string? DeliveryNoteNumber,
    string? CertificateOfAnalysisReference,
    Guid SupplierId,
    string SupplierCode,
    string SupplierName,
    string? SupplierContactPhone,
    Guid PurchaseOrderId,
    string PurchaseOrderNumber);

/// <summary>One step forward: lots made from the starting lot and the production batches that consumed it.</summary>
public sealed record RecallReportForwardDto(
    IReadOnlyList<RecallReportOutputLotDto> OutputLots,
    IReadOnlyList<RecallReportBatchDto> ProductionBatches);

public sealed record RecallReportOutputLotDto(
    Guid LotId,
    string Sku,
    string LotCode,
    string LotType,
    string Disposition,
    decimal QuantityOnHand,
    string Uom,
    decimal QuantityFromStartingLot,
    Guid TransformationId,
    string ProcessStep,
    string? BatchNumber,
    DateTimeOffset ProducedAt);

public sealed record RecallReportBatchDto(
    Guid ProductionBatchId,
    string BatchNumber,
    string Status,
    Guid ProductionOrderId,
    string? ProductionOrderNumber,
    string? ProductSku,
    decimal QuantityConsumed,
    Guid? OutputLotId,
    string? OutputLotCode,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt);

/// <summary>
/// A commerce (sales) order that stock of the starting lot (<c>Relation = "starting"</c>) or of a
/// downstream lot (<c>Relation = "downstream"</c>) was allocated or reserved to.
/// <see cref="CustomerId"/> is the buyer from the Commerce order event, when Manufacturing received it.
/// </summary>
public sealed record RecallReportCustomerOrderDto(
    Guid SalesOrderId,
    string? CustomerId,
    DateTimeOffset? OrderPlacedAt,
    Guid LotId,
    string LotCode,
    string Sku,
    string Relation,
    decimal Quantity,
    string Uom,
    string ReservationStatus,
    DateTimeOffset ReservedAt);

/// <summary>
/// Stock of the starting lot (<c>Relation = "starting"</c>) or of a downstream lot (<c>"downstream"</c>) that
/// left the factory on a shipped commerce order. <see cref="Quantity"/> is in the lot's unit.
/// </summary>
public sealed record RecallReportShipmentDto(
    Guid SalesOrderId,
    string OrderNumber,
    string CustomerId,
    string CustomerName,
    string? ShipTo,
    DateTimeOffset ShippedAt,
    Guid LotId,
    string LotCode,
    string Sku,
    string Relation,
    decimal Quantity,
    string Uom);

/// <summary>
/// Quantities of the starting lot, in its own unit. <see cref="QuantityShipped"/> is what left the factory
/// on shipped orders (compare with <see cref="QuantityProduced"/>); the shipped counts cover the starting
/// lot and every downstream lot.
/// </summary>
public sealed record RecallReportTotalsDto(
    string Uom,
    decimal QuantityProduced,
    decimal QuantityConsumedInProduction,
    decimal QuantityInStock,
    decimal QuantityAllocated,
    int InputLotCount,
    int OutputLotCount,
    int SupplierCount,
    int DownstreamLotCount,
    int CustomerOrderCount,
    decimal QuantityShipped = 0,
    int ShippedOrderCount = 0,
    int ShippedCustomerCount = 0);

/// <param name="LotId">Lot the drill traces.</param>
/// <param name="Scenario">What the drill simulates, e.g. "Foreign body complaint".</param>
/// <param name="TargetMinutes">Time allowed to complete the drill; defaults to 240 (4 hours).</param>
public sealed record StartRecallDrillRequest(Guid LotId, string? Scenario = null, int? TargetMinutes = null);

public sealed record CompleteRecallDrillRequest(string? Notes = null);

/// <summary>
/// A mock recall. <see cref="ElapsedSeconds"/> is computed by the server: completion minus start for a
/// completed drill, now minus start while it is in progress. <see cref="ReportSnapshot"/> is the report
/// as it stood when the drill started; list responses leave it out.
/// </summary>
public sealed record RecallDrillDto(
    Guid Id,
    string TenantKey,
    Guid LotId,
    string LotCode,
    string Sku,
    string Status,
    string? Scenario,
    int TargetMinutes,
    string StartedBy,
    DateTimeOffset StartedAt,
    string? CompletedBy,
    DateTimeOffset? CompletedAt,
    long ElapsedSeconds,
    bool? WithinTarget,
    string? CompletionNotes,
    int ImpactedLotCount,
    int CustomerOrderCount,
    RecallReportDto? ReportSnapshot);
