using Microsoft.Extensions.Options;
using His.Hope.CommerceService.Application.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

public sealed record CommercePersonalDataExport(
    string UserId,
    DateTimeOffset ExportedAt,
    object? Profile,
    IReadOnlyList<object> Orders,
    IReadOnlyList<object> Rfqs,
    IReadOnlyList<object> Notifications,
    IReadOnlyList<object> CompanyMemberships,
    IReadOnlyList<object> Carts);

public sealed record CommercePersonalDataErasure(
    bool ProfileAnonymized,
    int CartsDeleted,
    int NotificationsDeleted,
    int MembershipsRemoved,
    int OrdersKept,
    int RfqsKept);

/// <summary>
/// A buyer's personal data in CommerceService (Decree 13/2023/ND-CP: access and erasure on request).
/// Export: everything Commerce stores about the person. Erasure: the profile is anonymised, carts and notifications
/// are deleted and company memberships end; orders and quotes are kept because they are accounting records the law
/// requires Nacoms to retain (they keep the user id, PO and delivery address as issued). The identity account
/// itself is IdentityService's to delete.
/// </summary>
public sealed class CommercePersonalData(IDbContextFactory<CommerceDbContext> dbFactory)
{
    public const string ErasedName = "Đã xóa theo yêu cầu";

    public async Task<CommercePersonalDataExport> ExportAsync(string tenantKey, string userId, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(x => x.TenantKey == tenantKey && x.UserId == userId, cancellationToken);
        var orders = await db.Orders.AsNoTracking().Include(x => x.Lines)
            .Where(x => x.TenantKey == tenantKey && x.BuyerUserId == userId).OrderByDescending(x => x.CreatedAt).Take(5000)
            .ToListAsync(cancellationToken);
        var rfqs = await db.Rfqs.AsNoTracking().Include(x => x.Lines)
            .Where(x => x.TenantKey == tenantKey && x.BuyerUserId == userId).OrderByDescending(x => x.CreatedAt).Take(5000)
            .ToListAsync(cancellationToken);
        var notifications = await db.Notifications.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.UserId == userId).OrderByDescending(x => x.CreatedAt).Take(5000)
            .ToListAsync(cancellationToken);
        var memberships = await db.BuyerMembers.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.UserId == userId)
            .Join(db.BuyerOrganizations.AsNoTracking(), m => m.OrganizationId, o => o.Id,
                (m, o) => new { company = o.LegalName, o.TaxCode, m.Role, m.SpendingLimit, m.Status, m.JoinedAt, m.RemovedAt })
            .ToListAsync(cancellationToken);
        var cartPrefix = userId + "#org:";
        var carts = await db.Carts.AsNoTracking().Include(x => x.Lines)
            .Where(x => x.TenantKey == tenantKey && (x.UserId == userId || x.UserId.StartsWith(cartPrefix)))
            .ToListAsync(cancellationToken);

        return new CommercePersonalDataExport(
            userId,
            DateTimeOffset.UtcNow,
            profile is null ? null : new { profile.DisplayName, profile.Email, profile.Phone, profile.CompanyName, profile.TaxCode, profile.CompanyAddress, profile.PriceTier, profile.UpdatedAt },
            orders.Select(o => (object)new
            {
                o.Id, o.Status, o.TotalAmount, o.Currency, o.CreatedAt, o.PoNumber, o.DeliveryAddress, o.DeliveryNote, o.OrganizationId,
                lines = o.Lines.Select(l => new { l.Sku, l.Name, l.Quantity, l.UnitPrice }),
            }).ToArray(),
            rfqs.Select(r => (object)new
            {
                r.Id, r.Status, r.Message, r.QuotedTotal, r.CreatedAt, r.RespondedAt, r.OrganizationId,
                lines = r.Lines.Select(l => new { l.ProductId, l.Quantity, l.Notes, l.QuotedUnitPrice }),
            }).ToArray(),
            notifications.Select(n => (object)new { n.Title, n.Message, n.CreatedAt, n.IsRead }).ToArray(),
            memberships.Cast<object>().ToArray(),
            carts.Select(c => (object)new { c.UserId, c.UpdatedAt, lines = c.Lines.Select(l => new { l.ProductId, l.Quantity }) }).ToArray());
    }

    public async Task<CommercePersonalDataErasure> EraseAsync(string tenantKey, string userId, string reason, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = DateTimeOffset.UtcNow;

            var profile = await db.Profiles.SingleOrDefaultAsync(x => x.TenantKey == tenantKey && x.UserId == userId, cancellationToken);
            if (profile is not null)
            {
                profile.DisplayName = ErasedName;
                profile.Email = "";
                profile.Phone = "";
                profile.CompanyAddress = "";
                profile.UpdatedAt = now;
            }

            var cartPrefix = userId + "#org:";
            var carts = await db.Carts.Include(x => x.Lines)
                .Where(x => x.TenantKey == tenantKey && (x.UserId == userId || x.UserId.StartsWith(cartPrefix)))
                .ToListAsync(cancellationToken);
            db.CartLines.RemoveRange(carts.SelectMany(c => c.Lines));
            db.Carts.RemoveRange(carts);

            var notifications = await db.Notifications.Where(x => x.TenantKey == tenantKey && x.UserId == userId).ToListAsync(cancellationToken);
            db.Notifications.RemoveRange(notifications);

            var memberships = await db.BuyerMembers
                .Where(x => x.TenantKey == tenantKey && x.UserId == userId && x.Status != BuyerMemberStatuses.Removed)
                .ToListAsync(cancellationToken);
            foreach (var member in memberships)
            {
                member.Status = BuyerMemberStatuses.Removed;
                member.RemovedAt = now;
            }

            var orders = await db.Orders.CountAsync(x => x.TenantKey == tenantKey && x.BuyerUserId == userId, cancellationToken);
            var rfqs = await db.Rfqs.CountAsync(x => x.TenantKey == tenantKey && x.BuyerUserId == userId, cancellationToken);
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "customer", userId, "customer.personal_data_erased",
                [
                    new CommerceAuditChange("reason", null, reason.Trim()),
                    new CommerceAuditChange("carts", carts.Count, 0),
                    new CommerceAuditChange("notifications", notifications.Count, 0),
                    new CommerceAuditChange("memberships", memberships.Count, 0),
                ],
                cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new CommercePersonalDataErasure(profile is not null, carts.Count, notifications.Count, memberships.Count, orders, rfqs);
        });
    }

    /// <summary>Retention: deletes notifications and untouched carts older than the given ages in one tenant.</summary>
    public async Task<(int Notifications, int Carts)> PurgeAsync(string tenantKey, TimeSpan notificationAge, TimeSpan cartAge, CancellationToken cancellationToken)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        using var scope = His.Hope.AspNetCore.Tenancy.HisHopeTenantScope.Begin(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var noticeCutoff = now - notificationAge;
        var cartCutoff = now - cartAge;
        var notifications = await db.Notifications.Where(x => x.TenantKey == tenantKey && x.CreatedAt < noticeCutoff).ExecuteDeleteAsync(cancellationToken);
        var staleCarts = db.Carts.Where(x => x.TenantKey == tenantKey && x.UpdatedAt < cartCutoff);
        await db.CartLines.Where(l => l.TenantKey == tenantKey && staleCarts.Any(c => c.UserId == l.UserId)).ExecuteDeleteAsync(cancellationToken);
        var carts = await staleCarts.ExecuteDeleteAsync(cancellationToken);
        return (notifications, carts);
    }
}

/// <summary>
/// Retention settings (<c>Commerce:Retention</c>), shared by every step of <see cref="CommerceRetentionWorker"/>.
/// </summary>
public sealed class CommerceRetentionOptions
{
    public const string SectionName = "Commerce:Retention";

    /// <summary>false turns the whole daily run off.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Notifications older than this are deleted (Decree 13/2023: keep personal data no longer than needed). 30-3650.</summary>
    public int NotificationDays { get; set; } = 365;

    /// <summary>Carts not touched for this long are deleted. 7-3650.</summary>
    public int CartDays { get; set; } = 180;

    /// <summary>
    /// Plan 2.8: business records soft-deleted longer ago than this are purged by <see cref="CommerceRetentionPurge"/>.
    /// 1-100. The receivables ledger follows <see cref="LedgerYears"/>; the audit trail is never purged.
    /// </summary>
    public int Years { get; set; } = CommerceRetentionPurge.DefaultRetentionYears;

    /// <summary>
    /// Receivables ledger rows (invoices, payments, credit notes, adjustments) are kept this many years from their
    /// document date before <see cref="CommerceRetentionPurge"/> may remove them. Default and minimum 10 (Vietnamese
    /// accounting law); a lower value is raised to 10.
    /// </summary>
    public int LedgerYears { get; set; } = CommerceRetentionPurge.DefaultLedgerYears;
}

/// <summary>
/// Daily retention run (<see cref="CommerceRetentionOptions"/>): notifications older than NotificationDays (default 365)
/// and carts not touched for CartDays (default 180) are deleted per tenant; then rows soft-deleted longer ago than
/// Years (default 7), and ledger rows older than LedgerYears (default 10), are purged across tenants by
/// <see cref="CommerceRetentionPurge"/> (plan 2.8).
/// Enabled=false turns it off.
/// </summary>
public sealed class CommerceRetentionWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<CommerceRetentionOptions> options,
    ILogger<CommerceRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled) return;
        var notificationAge = TimeSpan.FromDays(Math.Clamp(settings.NotificationDays, 30, 3650));
        var cartAge = TimeSpan.FromDays(Math.Clamp(settings.CartDays, 7, 3650));
        var retentionYears = Math.Clamp(settings.Years, 1, 100);
        var ledgerYears = Math.Clamp(settings.LedgerYears, CommerceRetentionPurge.MinimumLedgerYears, 100);
        var tenants = configuration.GetSection("Commerce:Organizations:ApprovalExpiryTenants").Get<string[]>() is { Length: > 0 } configured
            ? configured
            : [configuration["Commerce:BuyerInvitations:BuyerTenantKey"] is { Length: > 0 } buyerTenant ? buyerTenant : "manufacturing"];
        // First run an hour after start, so a deploy never coincides with a large delete.
        try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); } catch (OperationCanceledException) { return; }
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            foreach (var tenant in tenants)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    if (scope.ServiceProvider.GetService<CommercePersonalData>() is not { } personalData) break;
                    var (notifications, carts) = await personalData.PurgeAsync(tenant, notificationAge, cartAge, stoppingToken);
                    if (notifications + carts > 0)
                        logger.LogInformation("Retention removed {Notifications} notification(s) and {Carts} cart(s) in tenant {Tenant}", notifications, carts, tenant);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Retention run failed for tenant {Tenant}; retrying tomorrow", tenant);
                }
            }

            // Plan 2.8: soft-deleted business records past retention. Discovers its own tenants (ADR 019).
            try
            {
                using var scope = scopeFactory.CreateScope();
                if (scope.ServiceProvider.GetService<CommerceRetentionPurge>() is { } purge)
                {
                    var summary = await purge.PurgeAsync(DateTimeOffset.UtcNow, retentionYears, ledgerYears, stoppingToken);
                    if (summary.Total > 0)
                        logger.LogInformation(
                            "Retention purged soft-deleted records older than {RetentionYears} years and ledger rows older than {LedgerYears} years: {@Summary}",
                            retentionYears, ledgerYears, summary);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Soft-deleted record purge failed; retrying tomorrow");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
