using System.Text.Json;
using His.Hope.AspNetCore.Tenancy;
using His.Hope.ManufacturingService.Application.Ports;
using His.Hope.ManufacturingService.Infrastructure.Observability;
using His.Hope.ManufacturingService.Infrastructure.Persistence;
using His.Hope.Persistence.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

public sealed record ManufacturingAutomationRunSummary(
    int ExpiredReservations,
    int HeldExpiredLots,
    int ExpiredSupplierCertificates,
    int ExpiredMaterialApprovals,
    int RetiredRecipes,
    int RetiredInspectionPlans,
    int GeneratedMaintenanceWorkOrders,
    int ReconciledSignatures = 0)
{
    public static ManufacturingAutomationRunSummary Empty { get; } = new(0, 0, 0, 0, 0, 0, 0);

    public ManufacturingAutomationRunSummary Add(ManufacturingAutomationRunSummary other) => new(
        ExpiredReservations + other.ExpiredReservations,
        HeldExpiredLots + other.HeldExpiredLots,
        ExpiredSupplierCertificates + other.ExpiredSupplierCertificates,
        ExpiredMaterialApprovals + other.ExpiredMaterialApprovals,
        RetiredRecipes + other.RetiredRecipes,
        RetiredInspectionPlans + other.RetiredInspectionPlans,
        GeneratedMaintenanceWorkOrders + other.GeneratedMaintenanceWorkOrders,
        ReconciledSignatures + other.ReconciledSignatures);
}

/// <summary>
/// Lifecycle automation (reservation expiry, lot holds, certificate/approval expiry, recipe and
/// inspection-plan retirement, maintenance work orders) and the reconciliation of electronic
/// signatures left Pending (plan 2.1, <see cref="PostgresManufacturingStore.ReconcileStalePendingSignaturesAsync"/>).
/// </summary>
/// <remarks>
/// ADR 019 §6: a run first discovers the tenants that have due work on a connection (one
/// explicit cross-tenant read, <see cref="DiscoverDueTenantsAsync"/>), then processes each tenant
/// inside <see cref="HisHopeTenantScope.Begin"/> with its own transaction, so no transaction spans
/// more than one tenant and row-level security sees exactly that tenant. A session advisory lock
/// held for the whole run keeps one replica per database at a time (it shares the lock key with
/// the previous per-transaction lock, so mixed versions still exclude each other).
/// The batch limit applies per tenant and category.
/// </remarks>
public sealed class ManufacturingLifecycleAutomation
{
    private const string ServiceName = "manufacturing";
    private const string RunLockSql =
        "SELECT pg_try_advisory_lock(hashtext('his-hope:manufacturing:lifecycle-automation')) AS \"Value\"";
    private const string RunUnlockSql =
        "SELECT pg_advisory_unlock(hashtext('his-hope:manufacturing:lifecycle-automation')) AS \"Value\"";

    private readonly IHisHopeDbContextFactory<ManufacturingDbContext> _dbFactory;
    private readonly TenantRlsOptions _rlsOptions;
    private readonly ITenantPlacementRegistry? _placementRegistry;
    private readonly ILogger<ManufacturingLifecycleAutomation> _logger;
    private readonly TenantRlsCrossTenantDbContextFactory<ManufacturingDbContext>? _crossTenantFactory;

    public ManufacturingLifecycleAutomation(IHisHopeDbContextFactory<ManufacturingDbContext> dbFactory)
        : this(dbFactory, Options.Create(new TenantRlsOptions()), null, NullLogger<ManufacturingLifecycleAutomation>.Instance)
    {
    }

    public ManufacturingLifecycleAutomation(
        IHisHopeDbContextFactory<ManufacturingDbContext> dbFactory,
        IOptions<TenantRlsOptions> rlsOptions,
        ITenantPlacementRegistry? placementRegistry,
        ILogger<ManufacturingLifecycleAutomation> logger,
        TenantRlsCrossTenantDbContextFactory<ManufacturingDbContext>? crossTenantFactory = null)
    {
        _dbFactory = dbFactory;
        _rlsOptions = rlsOptions.Value;
        _placementRegistry = placementRegistry;
        _logger = logger;
        _crossTenantFactory = crossTenantFactory;
    }

    public async Task<ManufacturingAutomationRunSummary> RunOnceAsync(
        DateTimeOffset asOf,
        int maxItems,
        CancellationToken cancellationToken = default)
    {
        var totals = ManufacturingAutomationRunSummary.Empty;
        foreach (var connectionName in _dbFactory.GetRegisteredConnectionNames())
            totals = totals.Add(await RunOnceForConnectionAsync(connectionName, asOf, maxItems, cancellationToken));

        return totals;
    }

    private async Task<ManufacturingAutomationRunSummary> RunOnceForConnectionAsync(
        string connectionName,
        DateTimeOffset asOf,
        int maxItems,
        CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(maxItems, 1, 1_000);
        var now = asOf.ToUniversalTime();
        await using var lockDb = await _dbFactory.CreateDbContextForConnectionAsync(connectionName, cancellationToken);
        await lockDb.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            if (!await lockDb.Database.SqlQueryRaw<bool>(RunLockSql).SingleAsync(cancellationToken))
                return ManufacturingAutomationRunSummary.Empty;
            try
            {
                var totals = ManufacturingAutomationRunSummary.Empty;
                foreach (var tenantKey in await DiscoverDueTenantsAsync(connectionName, now, cancellationToken))
                    totals = totals.Add(await RunOnceForTenantAsync(connectionName, tenantKey, now, limit, cancellationToken));
                return totals;
            }
            finally
            {
                await lockDb.Database.SqlQueryRaw<bool>(RunUnlockSql).SingleAsync(CancellationToken.None);
            }
        }
        finally
        {
            await lockDb.Database.CloseConnectionAsync();
        }
    }

    private async Task<ManufacturingAutomationRunSummary> RunOnceForTenantAsync(
        string connectionName,
        string tenantKey,
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken)
    {
        using var tenantScope = HisHopeTenantScope.Begin(tenantKey);
        await using var db = await _dbFactory.CreateDbContextForConnectionAsync(connectionName, cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var today = DateOnly.FromDateTime(now.UtcDateTime);

            var expiredReservations = await ExpireReservationsAsync(db, tenantKey, now, limit, cancellationToken);
            var heldLots = await HoldExpiredLotsAsync(db, tenantKey, now, today, limit, cancellationToken);
            var expiredCertificates = await ExpireSupplierCertificatesAsync(db, tenantKey, now, limit, cancellationToken);
            var expiredApprovals = await ExpireMaterialApprovalsAsync(db, tenantKey, now, limit, cancellationToken);
            var retiredRecipes = await RetireExpiredRecipesAsync(db, tenantKey, now, limit, cancellationToken);
            var retiredInspectionPlans = await RetireExpiredInspectionPlansAsync(db, tenantKey, now, limit, cancellationToken);
            var workOrders = await GenerateDueMaintenanceWorkOrdersAsync(db, tenantKey, now, limit, cancellationToken);
            var signatures = await PostgresManufacturingStore.ReconcileStalePendingSignaturesAsync(db, tenantKey, now, limit, cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            ManufacturingMetrics.RecordSignaturesReconciled(ElectronicSignatureStatus.Signed, signatures.Signed);
            ManufacturingMetrics.RecordSignaturesReconciled(ElectronicSignatureStatus.Abandoned, signatures.Abandoned);
            if (signatures.Signed + signatures.Abandoned > 0)
                _logger.LogWarning(
                    "Reconciled stale Pending electronic signatures for tenant {TenantKey}: {Signed} Signed, {Abandoned} Abandoned",
                    tenantKey, signatures.Signed, signatures.Abandoned);
            return new ManufacturingAutomationRunSummary(
                expiredReservations, heldLots, expiredCertificates, expiredApprovals,
                retiredRecipes, retiredInspectionPlans, workOrders, signatures.Signed + signatures.Abandoned);
        });
    }

    /// <summary>
    /// CROSS-TENANT READ. The only query in this job that is not scoped to one tenant: it lists
    /// the tenants with due work on <paramref name="connectionName"/> and reads nothing else.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>RLS not enforced: runs on the service connection, which sees every row.</item>
    /// <item>RLS enforced and <c>TenantRls:CrossTenantVaultRole</c> configured (default connection
    /// only): runs on a Vault-leased login of that role (same host/database, no app.tenant_key),
    /// a member of the <c>&lt;db&gt;_cross_tenant</c> group whose read-only <c>tenant_cross_read</c>
    /// policy sees every tenant. <c>TenantRls:CrossTenantConnectionName</c> is the static
    /// alternative.</item>
    /// <item>RLS enforced without a cross-tenant connection: the service role would see no
    /// rows, so the job logs a warning and processes the configured fallback instead:
    /// <c>TenantRls:FallbackTenants</c> plus the active dedicated placements bound to this
    /// connection.</item>
    /// </list>
    /// </remarks>
    internal async Task<IReadOnlyList<string>> DiscoverDueTenantsAsync(
        string connectionName,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var noTenant = HisHopeTenantScope.Begin(null);
        ManufacturingDbContext? discoveryDb;
        if (!_rlsOptions.EnforceEffective)
            discoveryDb = await _dbFactory.CreateDbContextForConnectionAsync(connectionName, cancellationToken);
        else if (!IsDefaultConnection(connectionName))
            discoveryDb = null;
        else if (_crossTenantFactory is not null)
            discoveryDb = _crossTenantFactory.CreateDbContext();
        else if (!string.IsNullOrWhiteSpace(_rlsOptions.CrossTenantConnectionName))
            discoveryDb = await _dbFactory.CreateDbContextForConnectionAsync(_rlsOptions.CrossTenantConnectionName.Trim(), cancellationToken);
        else
            discoveryDb = null;

        if (discoveryDb is null)
        {
            var fallback = FallbackTenants(connectionName);
            _logger.LogWarning(
                "Tenant row-level security is enforced but no cross-tenant connection is configured for {ConnectionName}; " +
                "lifecycle automation processes {TenantCount} fallback tenants from TenantRls:FallbackTenants and dedicated placements",
                connectionName,
                fallback.Count);
            return fallback;
        }

        await using var db = discoveryDb;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var approved = ManufacturingStatusCodes.Approved;
        var released = ManufacturingStatusCodes.Released;
        var pendingSignature = ElectronicSignatureStatus.Pending;
        var staleSignature = now - PostgresManufacturingStore.PendingSignatureReconcileAfter;
        var tenants = await db.LotReservations.AsNoTracking()
                .Where(x => x.Status == "Reserved" && x.ExpiresAt != null && x.ExpiresAt <= now).Select(x => x.TenantKey)
            .Union(db.Lots.AsNoTracking()
                .Where(x => x.Disposition == released && x.BestBefore != null && x.BestBefore < today).Select(x => x.TenantKey))
            .Union(db.SupplierCertificates.AsNoTracking()
                .Where(x => x.Status == "Active" && x.ExpiresAt <= now).Select(x => x.TenantKey))
            .Union(db.SupplierMaterialApprovals.AsNoTracking()
                .Where(x => x.Status == approved && x.EffectiveTo != null && x.EffectiveTo <= now).Select(x => x.TenantKey))
            .Union(db.Recipes.AsNoTracking()
                .Where(x => x.Status == approved && x.EffectiveTo != null && x.EffectiveTo <= now).Select(x => x.TenantKey))
            .Union(db.InspectionPlanVersions.AsNoTracking()
                .Where(x => x.Status == approved && x.EffectiveTo != null && x.EffectiveTo <= now).Select(x => x.TenantKey))
            .Union(db.MaintenancePlans.AsNoTracking()
                .Where(x => x.Active && x.NextDueAt <= now).Select(x => x.TenantKey))
            .Union(db.Machines.AsNoTracking()
                .Where(x => x.Active && x.NextMaintenanceAt != null && x.NextMaintenanceAt <= now).Select(x => x.TenantKey))
            .Union(db.BusinessSignatures.AsNoTracking()
                .Where(x => x.Status == pendingSignature && x.CreatedAt != null && x.CreatedAt <= staleSignature).Select(x => x.TenantKey))
            .ToListAsync(cancellationToken);
        return tenants
            .Where(tenant => !string.IsNullOrWhiteSpace(tenant))
            .Select(tenant => tenant.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private bool IsDefaultConnection(string connectionName)
    {
        if (_placementRegistry is null)
            return true;
        return string.Equals(_placementRegistry.GetDefaultConnectionName(ServiceName), connectionName, StringComparison.OrdinalIgnoreCase);
    }

    private IReadOnlyList<string> FallbackTenants(string connectionName)
    {
        var tenants = new SortedSet<string>(StringComparer.Ordinal);
        if (IsDefaultConnection(connectionName))
        {
            foreach (var tenant in _rlsOptions.FallbackTenants.Where(x => !string.IsNullOrWhiteSpace(x)))
                tenants.Add(tenant.Trim());
        }

        if (_placementRegistry is not null)
        {
            foreach (var placement in _placementRegistry.GetDedicatedPlacements())
            {
                if (string.Equals(
                        _placementRegistry.ResolveConnectionName(ServiceName, placement.TenantKey),
                        connectionName,
                        StringComparison.OrdinalIgnoreCase))
                    tenants.Add(placement.TenantKey.Trim());
            }
        }

        return tenants.ToArray();
    }

    private static async Task<int> ExpireReservationsAsync(ManufacturingDbContext db, string tenantKey, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var reservations = await db.LotReservations
            .Where(x => x.TenantKey == tenantKey && x.Status == "Reserved" && x.ExpiresAt != null && x.ExpiresAt <= now)
            .OrderBy(x => x.ExpiresAt).Take(limit).ToListAsync(cancellationToken);
        foreach (var reservation in reservations)
        {
            reservation.Status = "Expired";
            db.InventoryTransactions.Add(new ManufacturingInventoryTransactionEntity
            {
                Id = Guid.NewGuid(), TenantKey = reservation.TenantKey, LotId = reservation.LotId,
                TransactionType = "Unreserve", Quantity = reservation.Quantity, Uom = reservation.Uom,
                FacilityId = "default", StockStatus = ManufacturingStatusCodes.Released, CorrelationId = reservation.Id, OccurredAt = now
            });
            db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
            {
                Id = Guid.NewGuid(),
                Type = "Manufacturing.InventoryReservationExpired.v1",
                Content = JsonSerializer.Serialize(new
                {
                    eventId = reservation.Id, schemaVersion = 1, occurredAt = now, correlationId = reservation.Id,
                    facilityId = "default", reservationId = reservation.Id, lotId = reservation.LotId,
                    tenantKey = reservation.TenantKey, quantity = reservation.Quantity,
                    referenceType = reservation.ReferenceType, referenceId = reservation.ReferenceId
                }),
                OccurredOn = now.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
            });
        }

        return reservations.Count;
    }

    private static async Task<int> HoldExpiredLotsAsync(ManufacturingDbContext db, string tenantKey, DateTimeOffset now, DateOnly today, int limit, CancellationToken cancellationToken)
    {
        var lots = await db.Lots
            .Where(x => x.TenantKey == tenantKey && x.Disposition == ManufacturingStatusCodes.Released && x.BestBefore != null && x.BestBefore < today)
            .OrderBy(x => x.BestBefore).Take(limit).ToListAsync(cancellationToken);
        foreach (var lot in lots)
        {
            var previousDisposition = lot.Disposition;
            var dispositionEventId = Guid.NewGuid();
            lot.Disposition = "Hold";
            lot.QualityStatus = "Expired";
            lot.UpdatedAt = now;
            db.LotStatusHistory.Add(new ManufacturingLotStatusHistoryEntity
            {
                Id = Guid.NewGuid(), LotId = lot.Id, TenantKey = lot.TenantKey,
                FromDisposition = previousDisposition, ToDisposition = lot.Disposition,
                Actor = "lifecycle-automation", ReasonCode = "best_before_expired",
                CorrelationId = dispositionEventId, OccurredAt = now
            });
            db.InventoryTransactions.Add(new ManufacturingInventoryTransactionEntity
            {
                Id = Guid.NewGuid(), TenantKey = lot.TenantKey, LotId = lot.Id, TransactionType = "Hold",
                Quantity = lot.Quantity, Uom = lot.Uom, FacilityId = "default", StockStatus = lot.Disposition,
                CorrelationId = dispositionEventId, OccurredAt = now
            });

            var activeReservations = await db.LotReservations
                .Where(x => x.TenantKey == lot.TenantKey && x.LotId == lot.Id && x.Status == "Reserved")
                .ToListAsync(cancellationToken);
            foreach (var reservation in activeReservations)
            {
                reservation.Status = ManufacturingStatusCodes.Cancelled;
                db.InventoryTransactions.Add(new ManufacturingInventoryTransactionEntity
                {
                    Id = Guid.NewGuid(), TenantKey = lot.TenantKey, LotId = lot.Id, TransactionType = "Unreserve",
                    Quantity = reservation.Quantity, Uom = reservation.Uom, FacilityId = "default",
                    StockStatus = lot.Disposition, CorrelationId = reservation.Id, OccurredAt = now
                });
                db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
                {
                    Id = Guid.NewGuid(), Type = "Manufacturing.InventoryReservationCancelled.v1",
                    Content = JsonSerializer.Serialize(new
                    {
                        eventId = reservation.Id, schemaVersion = 1, occurredAt = now, correlationId = reservation.Id,
                        facilityId = "default", reservationId = reservation.Id, lotId = lot.Id,
                        tenantKey = lot.TenantKey, quantity = reservation.Quantity,
                        reason = "lot_disposition_changed", disposition = lot.Disposition
                    }),
                    OccurredOn = now.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
                });
            }

            db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
            {
                Id = dispositionEventId, Type = "Manufacturing.LotDispositionChanged.v1",
                Content = JsonSerializer.Serialize(new
                {
                    eventId = dispositionEventId, schemaVersion = 1, occurredAt = now, correlationId = dispositionEventId,
                    facilityId = (string?)null, lotId = lot.Id, tenantKey = lot.TenantKey, disposition = lot.Disposition,
                    cancelledReservationCount = activeReservations.Count
                }),
                OccurredOn = now.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
            });
        }

        return lots.Count;
    }

    private static async Task<int> ExpireSupplierCertificatesAsync(ManufacturingDbContext db, string tenantKey, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var certificates = await db.SupplierCertificates
            .Where(x => x.TenantKey == tenantKey && x.Status == "Active" && x.ExpiresAt <= now)
            .OrderBy(x => x.ExpiresAt).Take(limit).ToListAsync(cancellationToken);
        foreach (var certificate in certificates)
        {
            certificate.Status = "Expired";
            db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
            {
                Id = Guid.NewGuid(), Type = "Manufacturing.SupplierCertificateExpired.v1",
                Content = JsonSerializer.Serialize(new
                {
                    eventId = certificate.Id, schemaVersion = 1, occurredAt = now, correlationId = certificate.Id,
                    certificateId = certificate.Id, tenantKey = certificate.TenantKey, supplierId = certificate.SupplierId
                }),
                OccurredOn = now.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
            });
        }

        return certificates.Count;
    }

    private static async Task<int> ExpireMaterialApprovalsAsync(ManufacturingDbContext db, string tenantKey, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var approvals = await db.SupplierMaterialApprovals
            .Where(x => x.TenantKey == tenantKey && x.Status == ManufacturingStatusCodes.Approved && x.EffectiveTo != null && x.EffectiveTo <= now)
            .OrderBy(x => x.EffectiveTo).Take(limit).ToListAsync(cancellationToken);
        foreach (var approval in approvals)
        {
            approval.Status = "Expired";
            db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
            {
                Id = Guid.NewGuid(), Type = "Manufacturing.SupplierMaterialApprovalExpired.v1",
                Content = JsonSerializer.Serialize(new
                {
                    eventId = approval.Id, schemaVersion = 1, occurredAt = now, correlationId = approval.Id,
                    approvalId = approval.Id, tenantKey = approval.TenantKey, supplierId = approval.SupplierId,
                    materialSku = approval.MaterialSku
                }),
                OccurredOn = now.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
            });
        }

        return approvals.Count;
    }

    private static async Task<int> RetireExpiredRecipesAsync(ManufacturingDbContext db, string tenantKey, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var recipes = await db.Recipes
            .Where(x => x.TenantKey == tenantKey && x.Status == ManufacturingStatusCodes.Approved && x.EffectiveTo != null && x.EffectiveTo <= now)
            .OrderBy(x => x.EffectiveTo).Take(limit).ToListAsync(cancellationToken);
        foreach (var recipe in recipes)
        {
            recipe.Status = "Retired";
            recipe.Active = false;
            db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
            {
                Id = Guid.NewGuid(), Type = "Manufacturing.RecipeVersionRetired.v1",
                Content = JsonSerializer.Serialize(new
                {
                    eventId = recipe.Id, schemaVersion = 1, occurredAt = now, correlationId = recipe.Id,
                    recipeId = recipe.Id, tenantKey = recipe.TenantKey, productSku = recipe.ProductSku, version = recipe.Version
                }),
                OccurredOn = now.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
            });
        }

        return recipes.Count;
    }

    private static async Task<int> RetireExpiredInspectionPlansAsync(ManufacturingDbContext db, string tenantKey, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var plans = await db.InspectionPlanVersions
            .Where(x => x.TenantKey == tenantKey && x.Status == ManufacturingStatusCodes.Approved && x.EffectiveTo != null && x.EffectiveTo <= now)
            .OrderBy(x => x.EffectiveTo).Take(limit).ToListAsync(cancellationToken);
        foreach (var plan in plans)
        {
            plan.Status = "Retired";
            db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
            {
                Id = Guid.NewGuid(), Type = "Manufacturing.InspectionPlanVersionRetired.v1",
                Content = JsonSerializer.Serialize(new
                {
                    eventId = plan.Id, schemaVersion = 1, occurredAt = now, correlationId = plan.Id,
                    planId = plan.Id, tenantKey = plan.TenantKey, planCode = plan.PlanCode, version = plan.Version
                }),
                OccurredOn = now.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
            });
        }

        return plans.Count;
    }

    private static async Task<int> GenerateDueMaintenanceWorkOrdersAsync(ManufacturingDbContext db, string tenantKey, DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var generated = 0;
        var duePlans = await db.MaintenancePlans
            .Where(x => x.TenantKey == tenantKey && x.Active && x.NextDueAt <= now)
            .OrderBy(x => x.NextDueAt).Take(limit).ToListAsync(cancellationToken);
        foreach (var plan in duePlans)
        {
            if (generated >= limit) break;
            if (await db.MaintenanceWorkOrders.AnyAsync(
                    x => x.TenantKey == plan.TenantKey && x.MachineId == plan.MachineId && x.Status == "Open",
                    cancellationToken))
                continue;

            var entity = new ManufacturingMaintenanceWorkOrderEntity
            {
                Id = Guid.NewGuid(), MachineId = plan.MachineId, TenantKey = plan.TenantKey, Status = "Open",
                MaintenanceType = plan.MaintenanceType, DueAt = plan.NextDueAt,
                AssignedTo = plan.AssignedTo, Notes = plan.Checklist, CreatedAt = now
            };
            db.MaintenanceWorkOrders.Add(entity);
            plan.LastGeneratedAt = now;
            plan.NextDueAt = plan.NextDueAt.AddDays(plan.FrequencyDays);
            AddMaintenanceWorkOrderOutbox(db, entity);
            generated++;
        }

        var dueMachines = await db.Machines
            .Where(x => x.TenantKey == tenantKey && x.Active && x.NextMaintenanceAt != null && x.NextMaintenanceAt <= now)
            .OrderBy(x => x.NextMaintenanceAt).Take(limit).ToListAsync(cancellationToken);
        foreach (var machine in dueMachines)
        {
            if (generated >= limit) break;
            if (await db.MaintenanceWorkOrders.AnyAsync(
                    x => x.TenantKey == machine.TenantKey && x.MachineId == machine.Id && x.Status == "Open",
                    cancellationToken))
                continue;

            var entity = new ManufacturingMaintenanceWorkOrderEntity
            {
                Id = Guid.NewGuid(), MachineId = machine.Id, TenantKey = machine.TenantKey, Status = "Open",
                MaintenanceType = "Preventive", DueAt = machine.NextMaintenanceAt!.Value,
                Notes = "Generated from machine maintenance schedule", CreatedAt = now
            };
            db.MaintenanceWorkOrders.Add(entity);
            AddMaintenanceWorkOrderOutbox(db, entity);
            generated++;
        }

        return generated;
    }

    private static void AddMaintenanceWorkOrderOutbox(ManufacturingDbContext db, ManufacturingMaintenanceWorkOrderEntity entity) =>
        db.OutboxMessages.Add(new ManufacturingOutboxMessageEntity
        {
            Id = Guid.NewGuid(), Type = "Manufacturing.MaintenanceWorkOrderCreated.v1",
            Content = JsonSerializer.Serialize(new
            {
                eventId = entity.Id, schemaVersion = 1, occurredAt = entity.CreatedAt, correlationId = entity.Id,
                facilityId = "default", machineId = entity.MachineId, tenantKey = entity.TenantKey,
                dueAt = entity.DueAt, maintenanceType = entity.MaintenanceType
            }),
            OccurredOn = entity.CreatedAt.UtcDateTime, Status = ManufacturingStatusCodes.Pending, RetryCount = 0
        });
}
