using His.Hope.AspNetCore.Tenancy;
using His.Hope.Persistence.Tenancy;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

public sealed record ManufacturingRetentionRunSummary(int PurchaseOrderLines, int QualityTestResults)
{
    public static ManufacturingRetentionRunSummary Empty { get; } = new(0, 0);

    public int Total => PurchaseOrderLines + QualityTestResults;

    public ManufacturingRetentionRunSummary Add(ManufacturingRetentionRunSummary other) =>
        new(PurchaseOrderLines + other.PurchaseOrderLines, QualityTestResults + other.QualityTestResults);
}

/// <summary>
/// Plan 2.8: record retention for Manufacturing.
/// </summary>
/// <remarks>
/// <para>Retention period: <c>Manufacturing:Retention:AuditYears</c> (default 7). FSSC 22000 asks
/// for records to be kept for at least the product's shelf life plus one year; seven years covers
/// every Manufacturing product line with margin.</para>
/// <para>The purge hard-deletes ONLY rows that the application soft-deleted (<c>is_deleted</c>)
/// longer ago than the retention period: purchase order lines replaced while a PO was a draft and
/// quality test results replaced when an inspection was re-recorded. Nothing else is purged.</para>
/// <para>The audit trail (<c>manufacturing_audit_events</c>) is NEVER purged: each row is linked
/// into the tenant's SHA-256 chain (plan 2.2), and deleting any row would break verification of
/// every later row. Audit rows are retained indefinitely; archiving them, if ever needed, must move
/// whole chains. Each purge that removes rows appends one <c>RetentionPurge</c> audit event with
/// the counts.</para>
/// <para>ADR 019: tenants are discovered with one cross-tenant read per connection (same rules as
/// <see cref="ManufacturingLifecycleAutomation"/>), then each tenant is purged inside its own
/// <see cref="HisHopeTenantScope"/>, so row-level security sees exactly that tenant.</para>
/// </remarks>
public sealed class ManufacturingRetentionPurge
{
    public const int DefaultAuditYears = 7;
    private const string ServiceName = "manufacturing";

    private readonly IHisHopeDbContextFactory<ManufacturingDbContext> _dbFactory;
    private readonly TenantRlsOptions _rlsOptions;
    private readonly ITenantPlacementRegistry? _placementRegistry;
    private readonly ILogger<ManufacturingRetentionPurge> _logger;
    private readonly TenantRlsCrossTenantDbContextFactory<ManufacturingDbContext>? _crossTenantFactory;

    public ManufacturingRetentionPurge(IHisHopeDbContextFactory<ManufacturingDbContext> dbFactory)
        : this(dbFactory, Options.Create(new TenantRlsOptions()), null, NullLogger<ManufacturingRetentionPurge>.Instance)
    {
    }

    public ManufacturingRetentionPurge(
        IHisHopeDbContextFactory<ManufacturingDbContext> dbFactory,
        IOptions<TenantRlsOptions> rlsOptions,
        ITenantPlacementRegistry? placementRegistry,
        ILogger<ManufacturingRetentionPurge> logger,
        TenantRlsCrossTenantDbContextFactory<ManufacturingDbContext>? crossTenantFactory = null)
    {
        _dbFactory = dbFactory;
        _rlsOptions = rlsOptions.Value;
        _placementRegistry = placementRegistry;
        _logger = logger;
        _crossTenantFactory = crossTenantFactory;
    }

    /// <summary>Purges soft-deleted rows deleted before <paramref name="asOf"/> minus <paramref name="retentionYears"/>.</summary>
    public async Task<ManufacturingRetentionRunSummary> PurgeAsync(
        DateTimeOffset asOf,
        int retentionYears,
        CancellationToken cancellationToken = default)
    {
        if (retentionYears < 1)
            throw new ArgumentOutOfRangeException(nameof(retentionYears), retentionYears, "Retention must be at least one year.");
        var cutoff = asOf.UtcDateTime.AddYears(-retentionYears);
        var totals = ManufacturingRetentionRunSummary.Empty;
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
                    // One tenant (for example a row still referenced by a foreign key) must not
                    // stop the purge of the others; the next run retries it.
                    _logger.LogError(exception, "Manufacturing retention purge failed for tenant {TenantKey} on {ConnectionName}", tenantKey, connectionName);
                }
            }
        }

        return totals;
    }

    private async Task<ManufacturingRetentionRunSummary> PurgeTenantAsync(
        string connectionName,
        string tenantKey,
        DateTime cutoff,
        int retentionYears,
        CancellationToken cancellationToken)
    {
        using var tenantScope = HisHopeTenantScope.Begin(tenantKey);
        await using var db = await _dbFactory.CreateDbContextForConnectionAsync(connectionName, cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // ExecuteDelete bypasses the soft-delete interceptor on purpose: this is the hard delete.
            var lines = await SoftDeletedBefore(db.PurchaseOrderLines, cutoff)
                .Where(x => x.TenantKey == tenantKey)
                .ExecuteDeleteAsync(cancellationToken);
            var results = await SoftDeletedBefore(db.QualityTestResults, cutoff)
                .Where(x => x.TenantKey == tenantKey)
                .ExecuteDeleteAsync(cancellationToken);
            var summary = new ManufacturingRetentionRunSummary(lines, results);
            if (summary.Total > 0)
            {
                db.AuditEvents.Add(new ManufacturingAuditEventEntity
                {
                    Id = Guid.NewGuid(),
                    TenantKey = tenantKey,
                    EntityType = "RetentionPurge",
                    EntityId = Guid.NewGuid(),
                    Action = "Purged",
                    Actor = "system",
                    Details = $"retentionYears={retentionYears};deletedBefore={cutoff:O};purchaseOrderLines={lines};qualityTestResults={results}",
                    OccurredAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return summary;
        });
    }

    private static IQueryable<T> SoftDeletedBefore<T>(IQueryable<T> source, DateTime cutoff) where T : class =>
        source.IgnoreQueryFilters()
            .Where(x => EF.Property<bool?>(x, "IsDeleted") == true
                && EF.Property<DateTime?>(x, "DeletedAt") != null
                && EF.Property<DateTime?>(x, "DeletedAt") < cutoff);

    /// <summary>
    /// CROSS-TENANT READ: lists the tenants that have purgeable rows on the connection and reads
    /// nothing else. Connection selection matches <see cref="ManufacturingLifecycleAutomation"/>.
    /// </summary>
    private async Task<IReadOnlyList<string>> DiscoverTenantsAsync(string connectionName, DateTime cutoff, CancellationToken cancellationToken)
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
                "the retention purge processes {TenantCount} fallback tenants from TenantRls:FallbackTenants and dedicated placements",
                connectionName,
                fallback.Count);
            return fallback;
        }

        await using var db = discoveryDb;
        var tenants = await SoftDeletedBefore(db.PurchaseOrderLines.AsNoTracking(), cutoff).Select(x => x.TenantKey)
            .Union(SoftDeletedBefore(db.QualityTestResults.AsNoTracking(), cutoff).Select(x => x.TenantKey))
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
                if (string.Equals(
                        _placementRegistry.ResolveConnectionName(ServiceName, placement.TenantKey),
                        connectionName,
                        StringComparison.OrdinalIgnoreCase))
                    tenants.Add(placement.TenantKey.Trim());
            }
        }

        return tenants.ToArray();
    }
}

/// <summary>
/// Runs <see cref="ManufacturingRetentionPurge"/> every <c>Manufacturing:Retention:IntervalHours</c>
/// (default 24). <c>Manufacturing:Retention:Enabled=false</c> turns it off. A failed run is logged
/// and retried on the next tick; it never stops the host.
/// </summary>
public sealed class ManufacturingRetentionWorker(
    ManufacturingRetentionPurge purge,
    IConfiguration configuration,
    ILogger<ManufacturingRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Manufacturing:Retention:Enabled", true))
        {
            logger.LogInformation("Manufacturing retention purge is disabled by configuration.");
            return;
        }

        var retentionYears = Math.Clamp(
            configuration.GetValue("Manufacturing:Retention:AuditYears", ManufacturingRetentionPurge.DefaultAuditYears), 1, 100);
        var intervalHours = Math.Clamp(configuration.GetValue("Manufacturing:Retention:IntervalHours", 24), 1, 24 * 7);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(intervalHours));
        do
        {
            try
            {
                var summary = await purge.PurgeAsync(DateTimeOffset.UtcNow, retentionYears, stoppingToken);
                if (summary.Total > 0)
                    logger.LogInformation("Manufacturing retention purge removed soft-deleted rows older than {RetentionYears} years: {@Summary}", retentionYears, summary);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Manufacturing retention purge failed; it will be retried.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
