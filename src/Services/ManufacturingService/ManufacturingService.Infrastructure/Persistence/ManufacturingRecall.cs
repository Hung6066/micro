using System.Text.Json;
using His.Hope.Contracts.Commerce;
using His.Hope.Contracts.Manufacturing;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Domain;
using His.Hope.Persistence.Querying;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

/// <summary>
/// Recall report and mock recall drills (plan item 2.3). The report walks one step back and one step
/// forward from a lot over the transformation genealogy, production batches and purchase receipts,
/// and reuses <see cref="ManufacturingTraceabilityReadStore.GetRecallImpact"/> for the full downstream
/// set whose commerce allocations and shipments (<see cref="ManufacturingLotShipmentStore"/>) are listed.
/// </summary>
public sealed class ManufacturingRecallStore(
    IDbContextFactory<ManufacturingDbContext> dbFactory,
    ManufacturingTraceabilityReadStore traceability) : IManufacturingRecallStore
{
    public const string InProgressStatus = "InProgress";
    public const string CompletedStatus = "Completed";
    public const int DefaultTargetMinutes = 240;
    public const int MaxTargetMinutes = 7 * 24 * 60;
    private const string SalesOrderReference = "SalesOrder";
    private const int MaxDownstreamLots = 500;
    private static readonly string[] InboundTransactionTypes = ["Receipt", "Produce", "ProductionOutput", "OpeningBalance"];
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions OrderEventJson = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public async Task<RecallReportDto?> GetRecallReportAsync(Guid lotId, string tenantKey, string generatedBy, CancellationToken cancellationToken)
    {
        ManufacturingTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var lot = await db.Lots.AsNoTracking().TagUseCase("Manufacturing.Recall.GetLot")
            .SingleOrDefaultAsync(x => x.Id == lotId && x.TenantKey == tenantKey, cancellationToken);
        if (lot is null) return null;

        // One step back: the transformations that produced this lot (a completed production batch
        // also records one) and the lots they consumed.
        var producing = await db.Transformations.AsNoTracking().Include(x => x.Inputs)
            .Where(x => x.TenantKey == tenantKey && x.OutputLotId == lotId)
            .OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);

        // One step forward: transformations that consumed this lot, plus batches that consume or
        // reserved it (a batch still running has inputs but no transformation yet).
        var consumingIds = await db.TransformationInputs.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.LotId == lotId)
            .Select(x => x.TransformationId).Distinct().ToListAsync(cancellationToken);
        var consuming = await db.Transformations.AsNoTracking().Include(x => x.Inputs)
            .Where(x => x.TenantKey == tenantKey && consumingIds.Contains(x.Id))
            .OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var batchInputs = await db.ProductionBatchInputs.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.LotId == lotId).ToListAsync(cancellationToken);

        var outputLotIds = consuming.Select(x => x.OutputLotId).Distinct().ToList();
        var consumingBatchIds = batchInputs.Select(x => x.ProductionBatchId).Distinct().ToList();
        var batches = await db.ProductionBatches.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && (consumingBatchIds.Contains(x.Id)
                || (x.OutputLotId.HasValue && (x.OutputLotId == lotId || outputLotIds.Contains(x.OutputLotId.Value)))))
            .ToListAsync(cancellationToken);
        var orderIds = batches.Select(x => x.ProductionOrderId).Distinct().ToList();
        var orders = await db.ProductionOrders.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && orderIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var batchByOutputLot = batches.Where(x => x.OutputLotId.HasValue)
            .GroupBy(x => x.OutputLotId!.Value).ToDictionary(g => g.Key, g => g.First());

        var inputLotIds = producing.SelectMany(x => x.Inputs).Select(x => x.LotId).Distinct().ToList();
        var relatedLotIds = inputLotIds.Concat(outputLotIds)
            .Concat(batches.Where(x => x.OutputLotId.HasValue).Select(x => x.OutputLotId!.Value))
            .Distinct().ToList();
        var lots = await db.Lots.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && relatedLotIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        lots[lot.Id] = lot;

        var receiptLotIds = inputLotIds.Append(lotId).ToList();
        var receipts = await db.InboundReceipts.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && receiptLotIds.Contains(x.LotId))
            .OrderBy(x => x.ReceivedAt).ToListAsync(cancellationToken);
        var supplierIds = receipts.Select(x => x.SupplierId).Distinct().ToList();
        var suppliers = await db.Suppliers.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && supplierIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        var purchaseOrderIds = receipts.Select(x => x.PurchaseOrderId).Distinct().ToList();
        var purchaseOrders = await db.PurchaseOrders.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && purchaseOrderIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);

        var producedBy = producing.Select(t =>
        {
            var batch = batchByOutputLot.GetValueOrDefault(t.OutputLotId);
            var order = batch is null ? null : orders.GetValueOrDefault(batch.ProductionOrderId);
            return new RecallReportProductionRunDto(t.Id, t.ProcessStep, t.OutputLotId, t.InputQuantity, t.OutputQuantity,
                batch?.Id, batch?.BatchNumber, batch?.Status, batch?.ProductionOrderId, order?.OrderNumber, t.CreatedAt);
        }).ToList();
        // A batch that produced the lot without a transformation row (legacy data) still belongs here.
        foreach (var batch in batches.Where(x => x.OutputLotId == lotId && producedBy.All(p => p.ProductionBatchId != x.Id)))
        {
            var order = orders.GetValueOrDefault(batch.ProductionOrderId);
            producedBy.Add(new RecallReportProductionRunDto(Guid.Empty, $"production-batch:{batch.BatchNumber}", lotId, 0, batch.ActualOutputQuantity,
                batch.Id, batch.BatchNumber, batch.Status, batch.ProductionOrderId, order?.OrderNumber, batch.CompletedAt ?? batch.CreatedAt));
        }

        var inputLots = producing.SelectMany(t => t.Inputs.Select(i => (Transformation: t, Input: i)))
            .Where(x => lots.ContainsKey(x.Input.LotId))
            .Select(x =>
            {
                var input = lots[x.Input.LotId];
                return new RecallReportInputLotDto(input.Id, input.Sku, input.LotCode, input.LotType, input.Disposition, x.Input.Quantity, input.Uom,
                    x.Transformation.Id, batchByOutputLot.GetValueOrDefault(x.Transformation.OutputLotId)?.BatchNumber);
            })
            .OrderBy(x => x.LotCode, StringComparer.Ordinal).ToList();

        var supplierReceipts = receipts.Select(r =>
        {
            var supplier = suppliers.GetValueOrDefault(r.SupplierId);
            return new RecallReportSupplierReceiptDto(r.LotId, lots.GetValueOrDefault(r.LotId)?.LotCode ?? "", r.Id, r.ReceiptNumber, r.ReceivedAt,
                r.Quantity, r.AcceptedQuantity, r.Uom, r.SupplierLotCode, r.DeliveryNoteNumber, r.CertificateOfAnalysisReference,
                r.SupplierId, supplier?.Code ?? "", supplier?.Name ?? "", supplier?.ContactPhone,
                r.PurchaseOrderId, purchaseOrders.GetValueOrDefault(r.PurchaseOrderId)?.OrderNumber ?? "");
        }).ToList();

        var outputLots = consuming.Where(t => lots.ContainsKey(t.OutputLotId)).Select(t =>
        {
            var output = lots[t.OutputLotId];
            return new RecallReportOutputLotDto(output.Id, output.Sku, output.LotCode, output.LotType, output.Disposition, output.Quantity, output.Uom,
                t.Inputs.Where(i => i.LotId == lotId).Sum(i => i.Quantity), t.Id, t.ProcessStep,
                batchByOutputLot.GetValueOrDefault(t.OutputLotId)?.BatchNumber, t.CreatedAt);
        }).ToList();

        var consumedByBatch = batchInputs.GroupBy(x => x.ProductionBatchId).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        var forwardBatches = batches.Where(x => consumedByBatch.ContainsKey(x.Id)
                || (x.OutputLotId.HasValue && outputLotIds.Contains(x.OutputLotId.Value)))
            .Select(b =>
            {
                var order = orders.GetValueOrDefault(b.ProductionOrderId);
                var consumed = consumedByBatch.TryGetValue(b.Id, out var reserved)
                    ? reserved
                    : consuming.Where(t => t.OutputLotId == b.OutputLotId).SelectMany(t => t.Inputs).Where(i => i.LotId == lotId).Sum(i => i.Quantity);
                var outputLotCode = b.OutputLotId is { } outputLotId ? lots.GetValueOrDefault(outputLotId)?.LotCode : null;
                return new RecallReportBatchDto(b.Id, b.BatchNumber, b.Status, b.ProductionOrderId, order?.OrderNumber, order?.ProductSku,
                    consumed, b.OutputLotId, outputLotCode, b.StartedAt, b.CompletedAt);
            })
            .OrderBy(x => x.BatchNumber, StringComparer.Ordinal).ToList();

        // Every lot made from this one, however many steps down, can have reached a customer.
        var impact = traceability.GetRecallImpact(lotId, tenantKey, MaxDownstreamLots);
        var impactedLots = impact.Lots.ToDictionary(x => x.LotId);
        var impactedLotIds = impactedLots.Keys.ToList();
        var salesReservations = await db.LotReservations.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.ReferenceType == SalesOrderReference && impactedLotIds.Contains(x.LotId))
            .OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken);
        var orderKeys = salesReservations.Select(x => x.ReferenceId.ToString()).Distinct().ToList();
        var orderEvents = await db.EventReceipts.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.EventType == CommerceMessagingContract.OrderPlacedRoutingKey && orderKeys.Contains(x.AggregateId))
            .ToListAsync(cancellationToken);
        var buyers = orderEvents.GroupBy(x => x.AggregateId).ToDictionary(g => g.Key, g => ReadOrderEvent(g.First()));
        var customerOrders = salesReservations.Select(r =>
        {
            var impacted = impactedLots[r.LotId];
            var buyer = buyers.GetValueOrDefault(r.ReferenceId.ToString());
            return new RecallReportCustomerOrderDto(r.ReferenceId, buyer.CustomerId, buyer.PlacedAt, r.LotId, impacted.LotCode, impacted.Sku,
                r.LotId == lotId ? "starting" : "downstream", r.Quantity, r.Uom, r.Status, r.CreatedAt);
        }).ToList();

        // What actually left the factory (Commerce.OrderShipped.v1), for the lot and everything made from it.
        var shipmentRows = await db.LotShipments.AsNoTracking().TagUseCase("Manufacturing.Recall.GetShipments")
            .Where(x => x.TenantKey == tenantKey && x.LotId.HasValue && impactedLotIds.Contains(x.LotId.Value))
            .OrderBy(x => x.ShippedAt).ThenBy(x => x.OrderNumber)
            .ToListAsync(cancellationToken);
        var shipments = shipmentRows.Select(x =>
        {
            var impacted = impactedLots[x.LotId!.Value];
            return new RecallReportShipmentDto(x.SalesOrderId, x.OrderNumber, x.CustomerId, x.CustomerName, x.ShipTo, x.ShippedAt,
                x.LotId.Value, impacted.LotCode, impacted.Sku, x.LotId == lotId ? "starting" : "downstream", x.Quantity, x.Uom);
        }).ToList();
        var shipped = shipmentRows.Where(x => x.LotId == lotId).Sum(x => x.Quantity);

        var consumedInProduction = consuming.SelectMany(t => t.Inputs).Where(i => i.LotId == lotId).Sum(i => i.Quantity);
        var inbound = await db.InventoryTransactions.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.LotId == lotId && InboundTransactionTypes.Contains(x.TransactionType))
            .SumAsync(x => (decimal?)x.Quantity, cancellationToken) ?? 0;
        // Without inbound transactions (legacy data) rebuild what was made from what is left, used and shipped.
        var produced = inbound > 0 ? inbound : lot.Quantity + consumedInProduction + shipped;
        // Open allocations only: a shipped reservation is Consumed and counts in QuantityShipped instead.
        var allocated = salesReservations.Where(x => x.LotId == lotId && x.Status == "Reserved").Sum(x => x.Quantity);
        var totals = new RecallReportTotalsDto(lot.Uom, produced, consumedInProduction, lot.Quantity, allocated,
            inputLots.Select(x => x.LotId).Distinct().Count(), outputLots.Select(x => x.LotId).Distinct().Count(),
            supplierReceipts.Select(x => x.SupplierId).Distinct().Count(), impact.Lots.Count(x => x.LotId != lotId),
            customerOrders.Select(x => x.SalesOrderId).Distinct().Count(),
            shipped, shipments.Select(x => x.SalesOrderId).Distinct().Count(),
            shipments.Select(x => x.CustomerId).Distinct(StringComparer.Ordinal).Count());

        var lotDto = new RecallReportLotDto(lot.Id, lot.Sku, lot.LotCode, lot.LotType, lot.Disposition, lot.QualityStatus, lot.Quantity, lot.Uom,
            lot.ManufacturedOn, lot.BestBefore, lot.ReceivedAt, lot.SourceLotCode);
        return new RecallReportDto(tenantKey, lotDto,
            new RecallReportBackwardDto(producedBy, inputLots, supplierReceipts),
            new RecallReportForwardDto(outputLots, forwardBatches),
            customerOrders, impact.Lots, totals, DateTimeOffset.UtcNow, generatedBy, shipments);
    }

    public async Task<(RecallDrillDto? Drill, string? Error)> StartRecallDrillAsync(string tenantKey, string actor, StartRecallDrillRequest request, CancellationToken cancellationToken)
    {
        ManufacturingTenantGuard.Require(tenantKey);
        if (string.IsNullOrWhiteSpace(actor)) return (null, "invalid_recall_drill_actor");
        if (request.LotId == Guid.Empty || request.Scenario?.Length > 500
            || request.TargetMinutes is { } target && (target < 1 || target > MaxTargetMinutes))
            return (null, "invalid_recall_drill");

        var startedAt = DateTimeOffset.UtcNow;
        var report = await GetRecallReportAsync(request.LotId, tenantKey, actor.Trim(), cancellationToken);
        if (report is null) return (null, ManufacturingErrorCodes.LotNotFound);

        var entity = new ManufacturingRecallDrillEntity
        {
            Id = Guid.NewGuid(), TenantKey = tenantKey, LotId = report.Lot.LotId, LotCode = report.Lot.LotCode, Sku = report.Lot.Sku,
            Status = InProgressStatus, Scenario = string.IsNullOrWhiteSpace(request.Scenario) ? null : request.Scenario.Trim(),
            TargetMinutes = request.TargetMinutes ?? DefaultTargetMinutes, StartedBy = actor.Trim(), StartedAt = startedAt,
            ImpactedLotCount = report.DownstreamImpact.Count, CustomerOrderCount = report.Totals.CustomerOrderCount,
            ReportSnapshot = JsonSerializer.Serialize(report, SnapshotJson), ReportGeneratedAt = report.GeneratedAt,
        };
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        db.RecallDrills.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        return (ToDto(entity, includeSnapshot: true), null);
    }

    public async Task<(RecallDrillDto? Drill, string? Error)> CompleteRecallDrillAsync(Guid drillId, string tenantKey, string actor, CompleteRecallDrillRequest request, CancellationToken cancellationToken)
    {
        ManufacturingTenantGuard.Require(tenantKey);
        if (string.IsNullOrWhiteSpace(actor)) return (null, "invalid_recall_drill_actor");
        if (request.Notes?.Length > 4000) return (null, "invalid_recall_drill");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.RecallDrills.SingleOrDefaultAsync(x => x.Id == drillId && x.TenantKey == tenantKey, cancellationToken);
        if (entity is null) return (null, "recall_drill_not_found");
        if (entity.Status != InProgressStatus) return (null, "recall_drill_already_completed");

        var completedAt = DateTimeOffset.UtcNow;
        entity.Status = CompletedStatus;
        entity.CompletedBy = actor.Trim();
        entity.CompletedAt = completedAt;
        entity.ElapsedSeconds = Math.Max(0, (long)(completedAt - entity.StartedAt).TotalSeconds);
        entity.WithinTarget = entity.ElapsedSeconds <= entity.TargetMinutes * 60L;
        entity.CompletionNotes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        await db.SaveChangesAsync(cancellationToken);
        return (ToDto(entity, includeSnapshot: false), null);
    }

    public async Task<IReadOnlyList<RecallDrillDto>> GetRecallDrillsAsync(string tenantKey, Guid? lotId, string? status, int limit, int page, CancellationToken cancellationToken)
    {
        ManufacturingTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var query = db.RecallDrills.AsNoTracking().Where(x => x.TenantKey == tenantKey);
        if (lotId is { } id && id != Guid.Empty) query = query.Where(x => x.LotId == id);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status.Trim());
        var rows = await query.TagUseCase("Manufacturing.Recall.GetDrills")
            .OrderByDescending(x => x.StartedAt).ThenBy(x => x.Id)
            // The snapshot can be large; the list does not return it.
            .Select(x => new ManufacturingRecallDrillEntity
            {
                Id = x.Id, TenantKey = x.TenantKey, LotId = x.LotId, LotCode = x.LotCode, Sku = x.Sku, Status = x.Status, Scenario = x.Scenario,
                TargetMinutes = x.TargetMinutes, StartedBy = x.StartedBy, StartedAt = x.StartedAt, CompletedBy = x.CompletedBy,
                CompletedAt = x.CompletedAt, ElapsedSeconds = x.ElapsedSeconds, WithinTarget = x.WithinTarget, CompletionNotes = x.CompletionNotes,
                ImpactedLotCount = x.ImpactedLotCount, CustomerOrderCount = x.CustomerOrderCount, ReportGeneratedAt = x.ReportGeneratedAt,
            })
            .ApplyPage(page, limit)
            .ToListAsync(cancellationToken);
        return rows.Select(x => ToDto(x, includeSnapshot: false)).ToList();
    }

    public async Task<RecallDrillDto?> GetRecallDrillAsync(Guid drillId, string tenantKey, CancellationToken cancellationToken)
    {
        ManufacturingTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await db.RecallDrills.AsNoTracking().SingleOrDefaultAsync(x => x.Id == drillId && x.TenantKey == tenantKey, cancellationToken);
        return entity is null ? null : ToDto(entity, includeSnapshot: true);
    }

    private static RecallDrillDto ToDto(ManufacturingRecallDrillEntity x, bool includeSnapshot)
    {
        var elapsed = x.ElapsedSeconds ?? Math.Max(0, (long)(DateTimeOffset.UtcNow - x.StartedAt).TotalSeconds);
        var snapshot = includeSnapshot && !string.IsNullOrEmpty(x.ReportSnapshot)
            ? JsonSerializer.Deserialize<RecallReportDto>(x.ReportSnapshot, SnapshotJson)
            : null;
        return new RecallDrillDto(x.Id, x.TenantKey, x.LotId, x.LotCode, x.Sku, x.Status, x.Scenario, x.TargetMinutes, x.StartedBy, x.StartedAt,
            x.CompletedBy, x.CompletedAt, elapsed, x.WithinTarget, x.CompletionNotes, x.ImpactedLotCount, x.CustomerOrderCount, snapshot);
    }

    private static (string? CustomerId, DateTimeOffset? PlacedAt) ReadOrderEvent(ManufacturingEventReceiptEntity receipt)
    {
        try
        {
            var order = JsonSerializer.Deserialize<CommerceOrderPlacedV1>(receipt.Content, OrderEventJson);
            return (string.IsNullOrWhiteSpace(order?.BuyerUserId) ? null : order.BuyerUserId, order?.OccurredAt);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}

/// <summary>A mock recall drill. Lifecycle columns (created/updated/deleted) come from the shared data conventions.</summary>
public sealed class ManufacturingRecallDrillEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid LotId { get; set; }
    public string LotCode { get; set; } = "";
    public string Sku { get; set; } = "";
    public string Status { get; set; } = ManufacturingRecallStore.InProgressStatus;
    public string? Scenario { get; set; }
    public int TargetMinutes { get; set; } = ManufacturingRecallStore.DefaultTargetMinutes;
    public string StartedBy { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public string? CompletedBy { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    /// <summary>Completion minus start, computed by the server when the drill is completed.</summary>
    public long? ElapsedSeconds { get; set; }
    public bool? WithinTarget { get; set; }
    public string? CompletionNotes { get; set; }
    public int ImpactedLotCount { get; set; }
    public int CustomerOrderCount { get; set; }
    /// <summary>The recall report (JSON) as generated when the drill started.</summary>
    public string ReportSnapshot { get; set; } = "";
    public DateTimeOffset ReportGeneratedAt { get; set; }

    internal static void Configure(EntityTypeBuilder<ManufacturingRecallDrillEntity> entity)
    {
        entity.ToTable("manufacturing_recall_drills");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
        entity.Property(x => x.LotCode).HasMaxLength(100).IsRequired();
        entity.Property(x => x.Sku).IsRequired();
        entity.Property(x => x.Status).HasMaxLength(30).IsRequired();
        entity.Property(x => x.Scenario).HasMaxLength(500);
        entity.Property(x => x.StartedBy).HasMaxLength(200).IsRequired();
        entity.Property(x => x.CompletedBy).HasMaxLength(200);
        entity.Property(x => x.CompletionNotes).HasMaxLength(4000);
        entity.Property(x => x.ReportSnapshot).HasColumnType("jsonb").IsRequired();
        entity.HasIndex(x => new { x.TenantKey, x.StartedAt });
        entity.HasIndex(x => new { x.TenantKey, x.LotId, x.StartedAt });
        entity.HasOne<ManufacturingLotEntity>().WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
    }
}
