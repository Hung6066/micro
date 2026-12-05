using His.Hope.AspNetCore.Tenancy;
using His.Hope.Persistence.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

/// <summary>
/// Plan 2.8 for Commerce: which records are soft-deleted, which can never be deleted, and how the
/// soft-delete columns are mapped.
/// </summary>
/// <remarks>
/// <para><b>Soft-deleted business records</b> (<see cref="SoftDeleteTypes"/>): orders and their lines,
/// RFQs/quotes and their lines, buyer companies and their addresses. Deleting one through EF sets
/// <c>IsDeleted</c>, <c>DeletedAt</c> and <c>DeletedBy</c> instead of removing the row, and a global
/// query filter hides it. Before this change Commerce hard-deleted none of these (only cart lines, which
/// are a shopping basket, not a record), so the conversion is a guarantee for future code paths.</para>
/// <para><b>Legal records</b> (<see cref="LegalHoldTypes"/>): the receivables ledger
/// (<c>commerce_receivable_entries</c>: invoices, payments, credit notes, adjustments) and the
/// hash-chained audit trail (<c>commerce_audit_events</c>) are kept indefinitely and are never deleted by
/// software. Vietnamese accounting law requires bookkeeping documents for at least 10 years; that is a
/// minimum, not an expiry, and the platform keeps them permanently. An EF delete of either throws, their
/// database triggers refuse every UPDATE and DELETE, and <see cref="CommerceRetentionPurge"/> never touches
/// them. It also never removes an order or a buyer company that any ledger row references, so no ledger row
/// ever names a missing order. Removing an audit row would also break verification of every later row in the
/// tenant's chain.</para>
/// <para><b>Not covered</b>: cart lines (transient basket, hard-deleted as before), notifications,
/// the outbox, the manufacturing product mirror, and buyer profiles. A profile is a person's contact data
/// keyed by their user id; its lifecycle follows the person (erasure on request), not record retention.
/// Order approvals and shipments have no soft delete of their own: they belong to their order and are
/// purged with it.</para>
/// </remarks>
public static class CommerceRecordRetention
{
    public const string IsDeleted = "IsDeleted";
    public const string DeletedAt = "DeletedAt";
    public const string DeletedBy = "DeletedBy";

    public static readonly IReadOnlySet<Type> SoftDeleteTypes = new HashSet<Type>
    {
        typeof(CommerceOrderEntity),
        typeof(CommerceOrderLineEntity),
        typeof(CommerceRfqEntity),
        typeof(CommerceRfqLineEntity),
        typeof(CommerceBuyerOrganizationEntity),
        typeof(CommerceBuyerAddressEntity),
    };

    public static readonly IReadOnlySet<Type> LegalHoldTypes = new HashSet<Type>
    {
        typeof(CommerceReceivableEntryEntity),
        typeof(CommerceAuditEventEntity),
        typeof(His.Hope.CommerceService.Infrastructure.Accounting.CommerceMisaSyncItemEntity),
    };

    /// <summary>Adds the soft-delete shadow columns and query filters to <see cref="SoftDeleteTypes"/>.</summary>
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CommerceOrderEntity>(ConfigureSoftDelete);
        modelBuilder.Entity<CommerceOrderEntity>().HasQueryFilter(x => !EF.Property<bool>(x, IsDeleted));
        modelBuilder.Entity<CommerceOrderLineEntity>(ConfigureSoftDelete);
        modelBuilder.Entity<CommerceOrderLineEntity>().HasQueryFilter(x => !EF.Property<bool>(x, IsDeleted));
        modelBuilder.Entity<CommerceRfqEntity>(ConfigureSoftDelete);
        modelBuilder.Entity<CommerceRfqEntity>().HasQueryFilter(x => !EF.Property<bool>(x, IsDeleted));
        modelBuilder.Entity<CommerceRfqLineEntity>(ConfigureSoftDelete);
        modelBuilder.Entity<CommerceRfqLineEntity>().HasQueryFilter(x => !EF.Property<bool>(x, IsDeleted));
        modelBuilder.Entity<CommerceBuyerOrganizationEntity>(ConfigureSoftDelete);
        modelBuilder.Entity<CommerceBuyerOrganizationEntity>().HasQueryFilter(x => !EF.Property<bool>(x, IsDeleted));
        modelBuilder.Entity<CommerceBuyerAddressEntity>(ConfigureSoftDelete);
        modelBuilder.Entity<CommerceBuyerAddressEntity>().HasQueryFilter(x => !EF.Property<bool>(x, IsDeleted));
    }

    private static void ConfigureSoftDelete<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> entity) where T : class
    {
        entity.Property<bool>(IsDeleted).IsRequired().HasDefaultValue(false);
        entity.Property<DateTimeOffset?>(DeletedAt);
        entity.Property<string?>(DeletedBy).HasMaxLength(256);
    }

    internal static IQueryable<T> SoftDeletedBefore<T>(IQueryable<T> source, DateTimeOffset cutoff) where T : class =>
        source.IgnoreQueryFilters()
            .Where(x => EF.Property<bool>(x, IsDeleted)
                && EF.Property<DateTimeOffset?>(x, DeletedAt) != null
                && EF.Property<DateTimeOffset?>(x, DeletedAt) < cutoff);
}

/// <summary>
/// Turns EF deletes of Commerce business records into soft deletes and refuses deletes of legal records
/// (<see cref="CommerceRecordRetention"/>). Added by <see cref="CommerceDbContext"/> itself, so every
/// context (requests, workers, tests) gets it. Bulk <c>ExecuteDelete</c> bypasses interceptors; only
/// <see cref="CommerceRetentionPurge"/> uses it, on rows soft-deleted past retention (never on legal records).
/// </summary>
public sealed class CommerceSoftDeleteInterceptor : SaveChangesInterceptor
{
    public static CommerceSoftDeleteInterceptor Instance { get; } = new();

    private static readonly HttpContextAccessor HttpContext = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static void Apply(DbContext? context)
    {
        if (context is null) return;
        DateTimeOffset? now = null;
        foreach (var entry in context.ChangeTracker.Entries().Where(x => x.State == EntityState.Deleted).ToList())
        {
            var type = entry.Metadata.ClrType;
            if (CommerceRecordRetention.LegalHoldTypes.Contains(type))
                throw new InvalidOperationException($"commerce_legal_record_delete_refused:{entry.Metadata.GetTableName()}");
            if (!CommerceRecordRetention.SoftDeleteTypes.Contains(type))
                continue;

            now ??= DateTimeOffset.UtcNow;
            entry.State = EntityState.Modified;
            foreach (var property in entry.Properties)
                property.IsModified = false;
            entry.Property(CommerceRecordRetention.IsDeleted).CurrentValue = true;
            entry.Property(CommerceRecordRetention.DeletedAt).CurrentValue = now;
            entry.Property(CommerceRecordRetention.DeletedBy).CurrentValue = Actor();
            entry.Property(CommerceRecordRetention.IsDeleted).IsModified = true;
            entry.Property(CommerceRecordRetention.DeletedAt).IsModified = true;
            entry.Property(CommerceRecordRetention.DeletedBy).IsModified = true;
        }
    }

    private static string Actor()
    {
        var user = HttpContext.HttpContext?.User;
        var subject = user?.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Subject)?.Value ?? user?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var actor = string.IsNullOrWhiteSpace(subject) ? "system" : subject.Trim();
        return actor.Length <= 256 ? actor : actor[..256];
    }
}

public sealed record CommerceRetentionRunSummary(int Orders, int OrderLines, int Rfqs, int RfqLines, int BuyerOrganizations, int BuyerAddresses)
{
    public static CommerceRetentionRunSummary Empty { get; } = new(0, 0, 0, 0, 0, 0);

    public int Total => Orders + OrderLines + Rfqs + RfqLines + BuyerOrganizations + BuyerAddresses;

    public CommerceRetentionRunSummary Add(CommerceRetentionRunSummary other) => new(
        Orders + other.Orders, OrderLines + other.OrderLines, Rfqs + other.Rfqs, RfqLines + other.RfqLines,
        BuyerOrganizations + other.BuyerOrganizations, BuyerAddresses + other.BuyerAddresses);
}

/// <summary>
/// Plan 2.8: record retention for Commerce, the same policy as <c>ManufacturingRetentionPurge</c>.
/// </summary>
/// <remarks>
/// <para>Business records: <see cref="CommerceRetentionOptions.Years"/> (<c>Commerce:Retention:Years</c>, default 7;
/// FSSC 22000 asks for product shelf life plus one year, seven years covers every product line with margin).
/// Only rows soft-deleted longer ago than that are removed (<see cref="CommerceRecordRetention.SoftDeleteTypes"/>).</para>
/// <para>Never removed: the receivables ledger and the audit trail (see <see cref="CommerceRecordRetention"/>);
/// orders referenced by any ledger row (invoiced or paid sales) or by a buyer complaint, and their lines; buyer
/// companies with ledger rows or with orders/RFQs still stored. A purged order takes its lines (database cascade),
/// its approvals and its shipment with it. Each tenant run that removes rows appends one <c>retention.purged</c>
/// audit row with the counts, in the same transaction.</para>
/// <para>Run daily by <see cref="CommerceRetentionWorker"/>, after its notification and cart cleanup. ADR 019:
/// tenants are discovered with one cross-tenant read per connection (the cross-tenant login when RLS is enforced,
/// else the fallback tenants), then each tenant is purged inside its own <see cref="HisHopeTenantScope"/>, so
/// row-level security sees exactly that tenant.</para>
/// </remarks>
public sealed class CommerceRetentionPurge
{
    public const int DefaultRetentionYears = 7;
    private const string ServiceName = "commerce";

    private readonly IHisHopeDbContextFactory<CommerceDbContext> _dbFactory;
    private readonly TenantRlsOptions _rlsOptions;
    private readonly ITenantPlacementRegistry? _placementRegistry;
    private readonly ILogger<CommerceRetentionPurge> _logger;
    private readonly TenantRlsCrossTenantDbContextFactory<CommerceDbContext>? _crossTenantFactory;

    public CommerceRetentionPurge(IHisHopeDbContextFactory<CommerceDbContext> dbFactory)
        : this(dbFactory, Options.Create(new TenantRlsOptions()), null, NullLogger<CommerceRetentionPurge>.Instance)
    {
    }

    public CommerceRetentionPurge(
        IHisHopeDbContextFactory<CommerceDbContext> dbFactory,
        IOptions<TenantRlsOptions> rlsOptions,
        ITenantPlacementRegistry? placementRegistry,
        ILogger<CommerceRetentionPurge> logger,
        TenantRlsCrossTenantDbContextFactory<CommerceDbContext>? crossTenantFactory = null)
    {
        _dbFactory = dbFactory;
        _rlsOptions = rlsOptions.Value;
        _placementRegistry = placementRegistry;
        _logger = logger;
        _crossTenantFactory = crossTenantFactory;
    }

    /// <summary>Purges rows soft-deleted before <paramref name="asOf"/> minus <paramref name="retentionYears"/>.</summary>
    public async Task<CommerceRetentionRunSummary> PurgeAsync(DateTimeOffset asOf, int retentionYears, CancellationToken cancellationToken = default)
    {
        if (retentionYears < 1)
            throw new ArgumentOutOfRangeException(nameof(retentionYears), retentionYears, "Retention must be at least one year.");
        var cutoff = asOf.ToUniversalTime().AddYears(-retentionYears);
        var totals = CommerceRetentionRunSummary.Empty;
        foreach (var connectionName in _dbFactory.GetRegisteredConnectionNames())
        {
            foreach (var tenantKey in await DiscoverTenantsAsync(connectionName, cutoff, cancellationToken))
            {
                try
                {
                    totals = totals.Add(await PurgeTenantAsync(connectionName, tenantKey, cutoff, retentionYears, cancellationToken));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // One tenant must not stop the purge of the others; the next run retries it.
                    _logger.LogError(exception, "Commerce retention purge failed for tenant {TenantKey} on {ConnectionName}", tenantKey, connectionName);
                }
            }
        }

        return totals;
    }

    private async Task<CommerceRetentionRunSummary> PurgeTenantAsync(
        string connectionName, string tenantKey, DateTimeOffset cutoff, int retentionYears, CancellationToken cancellationToken)
    {
        using var tenantScope = HisHopeTenantScope.Begin(tenantKey);
        await using var db = await _dbFactory.CreateDbContextForConnectionAsync(connectionName, cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // ExecuteDelete bypasses CommerceSoftDeleteInterceptor on purpose: this is the hard delete. It never
            // targets the ledger or the audit trail.
            // Orders named by any ledger row are invoiced or paid sales: kept, like the ledger itself.
            var ledgerOrderIds = db.ReceivableEntries
                .Where(x => x.TenantKey == tenantKey && x.OrderId != null)
                .Select(x => x.OrderId!.Value);
            // A buyer complaint is the customer's record of a dispute: the order it names is kept with it.
            var complainedOrderIds = db.Complaints
                .Where(x => x.TenantKey == tenantKey && x.OrderId != null)
                .Select(x => x.OrderId!.Value);

            var orderIds = await CommerceRecordRetention.SoftDeletedBefore(db.Orders, cutoff)
                .Where(x => x.TenantKey == tenantKey && !ledgerOrderIds.Contains(x.Id) && !complainedOrderIds.Contains(x.Id))
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);

            if (orderIds.Count > 0)
            {
                await db.OrderApprovals.Where(x => x.TenantKey == tenantKey && orderIds.Contains(x.OrderId)).ExecuteDeleteAsync(cancellationToken);
                await db.Shipments.Where(x => x.TenantKey == tenantKey && orderIds.Contains(x.OrderId)).ExecuteDeleteAsync(cancellationToken);
            }

            // Lines removed from a kept order on their own; lines of a purged order go with it (cascade).
            var orderLines = await CommerceRecordRetention.SoftDeletedBefore(db.OrderLines, cutoff)
                .Where(x => x.TenantKey == tenantKey && !orderIds.Contains(x.OrderId)
                            && !ledgerOrderIds.Contains(x.OrderId) && !complainedOrderIds.Contains(x.OrderId))
                .ExecuteDeleteAsync(cancellationToken);
            var orders = orderIds.Count == 0 ? 0 : await db.Orders.IgnoreQueryFilters()
                .Where(x => x.TenantKey == tenantKey && orderIds.Contains(x.Id))
                .ExecuteDeleteAsync(cancellationToken);

            var rfqIds = await CommerceRecordRetention.SoftDeletedBefore(db.Rfqs, cutoff)
                .Where(x => x.TenantKey == tenantKey)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
            var rfqLines = await CommerceRecordRetention.SoftDeletedBefore(db.RfqLines, cutoff)
                .Where(x => x.TenantKey == tenantKey && !rfqIds.Contains(x.RfqId))
                .ExecuteDeleteAsync(cancellationToken);
            var rfqs = rfqIds.Count == 0 ? 0 : await db.Rfqs.IgnoreQueryFilters()
                .Where(x => x.TenantKey == tenantKey && rfqIds.Contains(x.Id))
                .ExecuteDeleteAsync(cancellationToken);

            var organizationIds = await CommerceRecordRetention.SoftDeletedBefore(db.BuyerOrganizations, cutoff)
                .Where(x => x.TenantKey == tenantKey
                    && !db.ReceivableEntries.Any(e => e.TenantKey == tenantKey && e.OrganizationId == x.Id)
                    && !db.Orders.IgnoreQueryFilters().Any(o => o.TenantKey == tenantKey && o.OrganizationId == x.Id)
                    && !db.Rfqs.IgnoreQueryFilters().Any(r => r.TenantKey == tenantKey && r.OrganizationId == x.Id))
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
            var addresses = await CommerceRecordRetention.SoftDeletedBefore(db.BuyerAddresses, cutoff)
                .Where(x => x.TenantKey == tenantKey && !organizationIds.Contains(x.OrganizationId))
                .ExecuteDeleteAsync(cancellationToken);
            var organizations = 0;
            if (organizationIds.Count > 0)
            {
                addresses += await db.BuyerAddresses.IgnoreQueryFilters()
                    .Where(x => x.TenantKey == tenantKey && organizationIds.Contains(x.OrganizationId))
                    .ExecuteDeleteAsync(cancellationToken);
                await db.BuyerMembers.Where(x => x.TenantKey == tenantKey && organizationIds.Contains(x.OrganizationId))
                    .ExecuteDeleteAsync(cancellationToken);
                organizations = await db.BuyerOrganizations.IgnoreQueryFilters()
                    .Where(x => x.TenantKey == tenantKey && organizationIds.Contains(x.Id))
                    .ExecuteDeleteAsync(cancellationToken);
            }

            var summary = new CommerceRetentionRunSummary(orders, orderLines, rfqs, rfqLines, organizations, addresses);
            if (summary.Total > 0)
            {
                await CommerceAuditWriter.AppendAsync(db, tenantKey, "retention", Guid.NewGuid().ToString("D"), "retention.purged",
                [
                    new CommerceAuditChange("retentionYears", null, retentionYears),
                    new CommerceAuditChange("deletedBefore", null, cutoff.ToString("O")),
                    new CommerceAuditChange("orders", null, orders),
                    new CommerceAuditChange("orderLines", null, orderLines),
                    new CommerceAuditChange("rfqs", null, rfqs),
                    new CommerceAuditChange("rfqLines", null, rfqLines),
                    new CommerceAuditChange("buyerOrganizations", null, organizations),
                    new CommerceAuditChange("buyerAddresses", null, addresses),
                ], cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return summary;
        });
    }

    /// <summary>
    /// CROSS-TENANT READ: lists the tenants that have purgeable rows on the connection and reads nothing else.
    /// </summary>
    private async Task<IReadOnlyList<string>> DiscoverTenantsAsync(
        string connectionName, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        using var noTenant = HisHopeTenantScope.Begin(null);
        CommerceDbContext? discoveryDb;
        if (!_rlsOptions.EnforceEffective)
            discoveryDb = await _dbFactory.CreateDbContextForConnectionAsync(connectionName, cancellationToken);
        else if (!IsDefaultConnection(connectionName))
            discoveryDb = null;
        else if (_crossTenantFactory is not null && _crossTenantFactory.Source != TenantRlsCrossTenantSource.None)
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
                "the Commerce retention purge processes {TenantCount} fallback tenants from TenantRls:FallbackTenants and dedicated placements",
                connectionName,
                fallback.Count);
            return fallback;
        }

        await using var db = discoveryDb;
        var tenants = await CommerceRecordRetention.SoftDeletedBefore(db.Orders.AsNoTracking(), cutoff).Select(x => x.TenantKey)
            .Union(CommerceRecordRetention.SoftDeletedBefore(db.OrderLines.AsNoTracking(), cutoff).Select(x => x.TenantKey))
            .Union(CommerceRecordRetention.SoftDeletedBefore(db.Rfqs.AsNoTracking(), cutoff).Select(x => x.TenantKey))
            .Union(CommerceRecordRetention.SoftDeletedBefore(db.RfqLines.AsNoTracking(), cutoff).Select(x => x.TenantKey))
            .Union(CommerceRecordRetention.SoftDeletedBefore(db.BuyerOrganizations.AsNoTracking(), cutoff).Select(x => x.TenantKey))
            .Union(CommerceRecordRetention.SoftDeletedBefore(db.BuyerAddresses.AsNoTracking(), cutoff).Select(x => x.TenantKey))
            .ToListAsync(cancellationToken);
        return tenants
            .Where(tenant => !string.IsNullOrWhiteSpace(tenant))
            .Select(tenant => tenant.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private bool IsDefaultConnection(string connectionName) =>
        _placementRegistry is null ||
        string.Equals(_placementRegistry.GetDefaultConnectionName(ServiceName), connectionName, StringComparison.OrdinalIgnoreCase);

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
                if (string.Equals(_placementRegistry.ResolveConnectionName(ServiceName, placement.TenantKey), connectionName, StringComparison.OrdinalIgnoreCase))
                    tenants.Add(placement.TenantKey.Trim());
            }
        }

        return tenants.ToArray();
    }
}
