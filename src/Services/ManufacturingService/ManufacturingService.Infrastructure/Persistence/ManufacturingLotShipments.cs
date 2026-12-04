using System.Text.Json;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

/// <summary>
/// Plan 2.3: what left the factory to which customer. Applies Commerce.OrderShipped.v1 to
/// <c>manufacturing_lot_shipments</c>, one row per (order, lot) the shipped stock came from.
/// </summary>
/// <remarks>
/// Commerce does not track lots, so the lots are resolved from the stock Manufacturing reserved for the
/// order when it allocated it (<see cref="ManufacturingReservationStore.AllocateCommerceOrderAsync"/>),
/// in the lot's own unit. A line that names its lots (<see cref="CommerceOrderShippedLineV1.LotIds"/>)
/// is limited to those lots. A line with no reservation is still recorded, without a lot, so the
/// shipment is never lost; it just cannot appear in a lot's recall report.
/// Shipping deducts stock: in the same transaction, each reservation the shipment came from becomes
/// <c>Consumed</c> (the status production uses for reservations it used up), the lot's on-hand quantity
/// drops by the reserved quantity, and a <c>Ship</c> inventory transaction is written (correlated to the
/// reservation, like Reserve/Unreserve). Available stock is unchanged by the shipment itself: the quantity
/// was already held by the reservation. A line without a reservation deducts nothing (no lot is guessed)
/// and is logged as a warning.
/// Idempotent: the event receipt (Commerce.OrderShipped.v1, order id) is written in the same
/// transaction, and its unique index decides when two deliveries race, so the same shipment never
/// deducts twice. Runs under the same per-order advisory lock as allocation and cancellation.
/// </remarks>
public sealed class ManufacturingLotShipmentStore(
    IDbContextFactory<ManufacturingDbContext> dbFactory,
    ILogger<ManufacturingLotShipmentStore>? logger = null)
{
    private const string SalesOrderReference = "SalesOrder";
    public const string ShipTransactionType = "Ship";
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <returns>The number of shipment rows written (0 on a duplicate delivery).</returns>
    public async Task<int> RecordCommerceShipmentAsync(CommerceOrderShippedV1 shipped, CancellationToken cancellationToken = default)
    {
        if (shipped.EventId == Guid.Empty || shipped.OrderId == Guid.Empty || string.IsNullOrWhiteSpace(shipped.TenantKey))
            throw new InvalidOperationException("invalid_commerce_order_shipment");
        if (shipped.Lines is null || shipped.Lines.Count == 0 || shipped.Lines.Any(x => string.IsNullOrWhiteSpace(x.Sku) || x.Quantity <= 0))
            throw new InvalidOperationException("invalid_commerce_order_shipment_lines");

        var tenantKey = shipped.TenantKey.Trim();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        var lockKey = shipped.OrderId.ToString("D");
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(hashtext({0}))", [lockKey], cancellationToken);
            try
            {
                return await strategy.ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                    const string eventType = CommerceMessagingContract.OrderShippedRoutingKey;
                    var aggregateId = shipped.OrderId.ToString();
                    if (await db.EventReceipts.AnyAsync(x => x.EventType == eventType && x.AggregateId == aggregateId, cancellationToken))
                        return 0;

                    // Only open reservations can be shipped (and consumed); released ones were cancelled.
                    var reservations = await db.LotReservations
                        .Where(x => x.TenantKey == tenantKey && x.ReferenceType == SalesOrderReference &&
                                    x.ReferenceId == shipped.OrderId && x.Status == "Reserved")
                        .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
                        .ToListAsync(cancellationToken);
                    var namedLotIds = shipped.Lines.SelectMany(x => x.LotIds ?? []).ToList();
                    var lotIds = reservations.Select(x => x.LotId).Concat(namedLotIds).Distinct().ToList();
                    var lots = await db.Lots.AsNoTracking()
                        .Where(x => x.TenantKey == tenantKey && lotIds.Contains(x.Id))
                        .ToDictionaryAsync(x => x.Id, cancellationToken);
                    var deductions = new Dictionary<Guid, decimal>();

                    var now = DateTimeOffset.UtcNow;
                    var used = new HashSet<Guid>();
                    var rows = new List<ManufacturingLotShipmentEntity>();
                    foreach (var line in shipped.Lines)
                    {
                        var sku = line.Sku.Trim();
                        var named = line.LotIds is { Count: > 0 } ids ? ids.ToHashSet() : null;
                        var picked = reservations
                            .Where(r => !used.Contains(r.Id) && lots.TryGetValue(r.LotId, out var lot) &&
                                        string.Equals(lot.Sku, sku, StringComparison.OrdinalIgnoreCase) &&
                                        (named is null || named.Contains(r.LotId)))
                            .ToList();
                        if (picked.Count > 0)
                        {
                            foreach (var reservation in picked)
                            {
                                used.Add(reservation.Id);
                                rows.Add(NewRow(shipped, tenantKey, line, sku, reservation.LotId, reservation.Id, reservation.Quantity, reservation.Uom, now));
                                var lot = lots[reservation.LotId];
                                reservation.Status = "Consumed";
                                deductions[lot.Id] = deductions.GetValueOrDefault(lot.Id) + reservation.Quantity;
                                db.InventoryTransactions.Add(new ManufacturingInventoryTransactionEntity
                                {
                                    Id = Guid.NewGuid(), TenantKey = tenantKey, LotId = lot.Id, TransactionType = ShipTransactionType,
                                    Quantity = reservation.Quantity, Uom = reservation.Uom, FacilityId = "default", StockStatus = lot.Disposition,
                                    CorrelationId = reservation.Id, OccurredAt = shipped.ShippedAt,
                                });
                            }
                            continue;
                        }

                        // No reservation: nothing is deducted. One named lot of this SKU takes the whole line
                        // (converted to the product's base unit when possible); otherwise the line is kept
                        // without a lot.
                        _logger.LogWarning(
                            "Commerce order {OrderId} shipped {Sku} without a stock reservation; recorded the shipment without deducting stock",
                            shipped.OrderId, sku);
                        var namedLot = named?.Count == 1 && lots.TryGetValue(named.First(), out var single) &&
                                       string.Equals(single.Sku, sku, StringComparison.OrdinalIgnoreCase)
                            ? single
                            : null;
                        if (namedLot is not null)
                        {
                            var (baseQuantity, baseUom, error) = await ManufacturingReservationStore.ResolveBaseQuantityAsync(
                                db, tenantKey, new CommerceOrderLineV1(string.Empty, sku, line.Quantity, 0, line.Uom), cancellationToken);
                            rows.Add(error is null
                                ? NewRow(shipped, tenantKey, line, sku, namedLot.Id, null, baseQuantity, baseUom ?? namedLot.Uom, now)
                                : NewRow(shipped, tenantKey, line, sku, namedLot.Id, null, line.Quantity, line.Uom ?? namedLot.Uom, now));
                        }
                        else
                        {
                            rows.Add(NewRow(shipped, tenantKey, line, sku, null, null, line.Quantity, line.Uom ?? string.Empty, now));
                        }
                    }

                    db.LotShipments.AddRange(rows);
                    // Atomic decrement: other orders may ship or consume from the same lot concurrently.
                    foreach (var (lotId, quantity) in deductions)
                    {
                        await db.Lots.Where(x => x.Id == lotId && x.TenantKey == tenantKey)
                            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Quantity, x => x.Quantity > quantity ? x.Quantity - quantity : 0m), cancellationToken);
                    }
                    db.EventReceipts.Add(new ManufacturingEventReceiptEntity
                    {
                        Id = shipped.EventId,
                        TenantKey = tenantKey,
                        EventType = eventType,
                        AggregateId = aggregateId,
                        Content = JsonSerializer.Serialize(shipped),
                        ReceivedAt = DateTime.UtcNow,
                    });
                    try
                    {
                        await db.SaveChangesAsync(cancellationToken);
                        await transaction.CommitAsync(cancellationToken);
                        return rows.Count;
                    }
                    catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return 0;
                    }
                });
            }
            finally
            {
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(hashtext({0}))", [lockKey], CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static ManufacturingLotShipmentEntity NewRow(
        CommerceOrderShippedV1 shipped, string tenantKey, CommerceOrderShippedLineV1 line, string sku,
        Guid? lotId, Guid? reservationId, decimal quantity, string uom, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        TenantKey = tenantKey,
        EventId = shipped.EventId,
        SalesOrderId = shipped.OrderId,
        OrderNumber = Truncate(shipped.OrderNumber, 50),
        CustomerId = Truncate(shipped.CustomerId, 200),
        CustomerName = Truncate(shipped.CustomerName, 300),
        BuyerUserId = Truncate(shipped.BuyerUserId, 200),
        OrganizationId = shipped.OrganizationId,
        ShipTo = string.IsNullOrWhiteSpace(shipped.ShipTo) ? null : Truncate(shipped.ShipTo, 500),
        PoNumber = string.IsNullOrWhiteSpace(shipped.PoNumber) ? null : Truncate(shipped.PoNumber, 100),
        ShippedAt = shipped.ShippedAt,
        Sku = Truncate(sku, 100),
        LotId = lotId,
        ReservationId = reservationId,
        Quantity = quantity,
        Uom = Truncate(uom, 30),
        OrderedQuantity = line.Quantity,
        OrderedUom = string.IsNullOrWhiteSpace(line.Uom) ? null : Truncate(line.Uom, 30),
        ReceivedAt = now,
    };

    private static string Truncate(string? value, int length)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length <= length ? trimmed : trimmed[..length];
    }
}

/// <summary>
/// One (shipped commerce order, lot) pair. <see cref="Quantity"/>/<see cref="Uom"/> are in the lot's unit;
/// <see cref="OrderedQuantity"/>/<see cref="OrderedUom"/> are the order line as the buyer ordered it.
/// <see cref="LotId"/> is null when the shipped line had no reservation to resolve its lot from.
/// Lifecycle columns come from the shared data conventions.
/// </summary>
public sealed class ManufacturingLotShipmentEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid EventId { get; set; }
    public Guid SalesOrderId { get; set; }
    public string OrderNumber { get; set; } = "";
    public string CustomerId { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string BuyerUserId { get; set; } = "";
    public Guid? OrganizationId { get; set; }
    public string? ShipTo { get; set; }
    public string? PoNumber { get; set; }
    public DateTimeOffset ShippedAt { get; set; }
    public string Sku { get; set; } = "";
    public Guid? LotId { get; set; }
    public Guid? ReservationId { get; set; }
    public decimal Quantity { get; set; }
    public string Uom { get; set; } = "";
    public decimal OrderedQuantity { get; set; }
    public string? OrderedUom { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }

    internal static void Configure(EntityTypeBuilder<ManufacturingLotShipmentEntity> entity)
    {
        entity.ToTable("manufacturing_lot_shipments");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.TenantKey).HasMaxLength(100).IsRequired();
        entity.Property(x => x.OrderNumber).HasMaxLength(50).IsRequired();
        entity.Property(x => x.CustomerId).HasMaxLength(200).IsRequired();
        entity.Property(x => x.CustomerName).HasMaxLength(300).IsRequired();
        entity.Property(x => x.BuyerUserId).HasMaxLength(200).IsRequired();
        entity.Property(x => x.ShipTo).HasMaxLength(500);
        entity.Property(x => x.PoNumber).HasMaxLength(100);
        entity.Property(x => x.Sku).HasMaxLength(100).IsRequired();
        entity.Property(x => x.Quantity).HasPrecision(18, 6);
        entity.Property(x => x.Uom).HasMaxLength(30).IsRequired();
        entity.Property(x => x.OrderedQuantity).HasPrecision(18, 6);
        entity.Property(x => x.OrderedUom).HasMaxLength(30);
        entity.HasIndex(x => new { x.TenantKey, x.LotId });
        entity.HasIndex(x => new { x.TenantKey, x.SalesOrderId });
        entity.HasIndex(x => new { x.TenantKey, x.ShippedAt });
        entity.HasOne<ManufacturingLotEntity>().WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
    }
}
