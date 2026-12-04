using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Organizations;
using His.Hope.Contracts.Commerce;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.CommerceService.Infrastructure.Persistence;

public sealed class CommerceOrderApprovalEntity
{
    public Guid Id { get; set; }
    public string TenantKey { get; set; } = "";
    public Guid OrderId { get; set; }
    public string ApproverUserId { get; set; } = "";
    /// <summary>approved or rejected.</summary>
    public string Decision { get; set; } = "";
    public string Comment { get; set; } = "";
    public DateTimeOffset DecidedAt { get; set; }
}

/// <summary>
/// Step 5 of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md: approvers of the buyer company decide
/// on an order waiting in "pending_approval". The last approval places it (OrderPlaced + payment request in the
/// same transaction); a rejection or an expired wait cancels it, and nothing was ever reserved.
/// </summary>
public sealed class PostgresCommerceOrderApprovalPersistence(IDbContextFactory<CommerceDbContext> dbFactory)
    : ICommerceOrderApprovalPersistence
{
    public async Task<(CommerceApprovalOutcome Outcome, CommerceOrderView? Order)> DecideAsync(
        Guid orderId,
        string tenantKey,
        Guid organizationId,
        string approverUserId,
        bool approve,
        string comment,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<(CommerceApprovalOutcome, CommerceOrderView?)>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Two approvers deciding at once serialize on the order row.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM commerce_orders WHERE \"Id\" = {orderId} AND \"TenantKey\" = {tenantKey} FOR UPDATE", cancellationToken);
            var order = await db.Orders.Include(x => x.Lines)
                .SingleOrDefaultAsync(x => x.Id == orderId && x.TenantKey == tenantKey && x.OrganizationId == organizationId, cancellationToken);
            if (order is null) return (CommerceApprovalOutcome.NotFound, null);
            if (order.Status != "pending_approval") return (CommerceApprovalOutcome.NotPending, null);
            if (order.BuyerUserId == approverUserId) return (CommerceApprovalOutcome.OwnOrder, null);
            if (await db.OrderApprovals.AnyAsync(x => x.TenantKey == tenantKey && x.OrderId == orderId && x.ApproverUserId == approverUserId, cancellationToken))
                return (CommerceApprovalOutcome.AlreadyDecided, null);

            if (now - order.CreatedAt > CommerceApprovalRules.Expiry)
            {
                await CancelAsync(db, order, "expired", cancellationToken);
                Notify(db, order, now, "Đơn hết hạn duyệt", $"Đơn {order.Id.ToString()[..8]} đã bị hủy vì chờ duyệt quá 7 ngày.");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (CommerceApprovalOutcome.Expired, null);
            }

            db.OrderApprovals.Add(new CommerceOrderApprovalEntity
            {
                Id = Guid.NewGuid(),
                TenantKey = tenantKey,
                OrderId = orderId,
                ApproverUserId = approverUserId,
                Decision = approve ? CommerceApprovalStatuses.Approved : CommerceApprovalStatuses.Rejected,
                Comment = comment.Trim(),
                DecidedAt = now,
            });

            CommerceApprovalOutcome outcome;
            if (!approve)
            {
                await CancelAsync(db, order, "rejected", cancellationToken);
                Notify(db, order, now, "Đơn bị từ chối",
                    $"Đơn {order.Id.ToString()[..8]} đã bị người duyệt của công ty từ chối{(comment.Trim().Length > 0 ? ": " + comment.Trim() : ".")}");
                outcome = CommerceApprovalOutcome.Rejected;
            }
            else
            {
                var approvals = 1 + await db.OrderApprovals.CountAsync(
                    x => x.TenantKey == tenantKey && x.OrderId == orderId && x.Decision == CommerceApprovalStatuses.Approved, cancellationToken);
                await CommerceAuditWriter.AppendAsync(db, tenantKey, "order", orderId.ToString("D"), "order.approval_given",
                    [new CommerceAuditChange("approvals", approvals - 1, approvals), new CommerceAuditChange("comment", null, comment.Trim())], cancellationToken);
                if (approvals >= order.RequiredApprovals &&
                    await CommerceCreditGate.NeedsReviewAsync(db, tenantKey, organizationId, order.TotalAmount, order.Id, now, cancellationToken))
                {
                    // Approved by the buyer, but over the credit limit: Nacoms reviews it next.
                    order.Status = "credit_review";
                    order.ApprovalStatus = CommerceApprovalStatuses.Approved;
                    await CommerceAuditWriter.AppendAsync(db, tenantKey, "order", orderId.ToString("D"), "order.status_changed",
                        [new CommerceAuditChange("status", "pending_approval", "credit_review")], cancellationToken);
                    outcome = CommerceApprovalOutcome.Placed;
                }
                else if (approvals >= order.RequiredApprovals)
                {
                    order.Status = "pending";
                    order.ApprovalStatus = CommerceApprovalStatuses.Approved;
                    await CommerceAuditWriter.AppendAsync(db, tenantKey, "order", orderId.ToString("D"), "order.status_changed",
                        [new CommerceAuditChange("status", "pending_approval", "pending")], cancellationToken);
                    var placed = new CommerceOrderPlacedV1(
                        Guid.NewGuid(), 1, now, order.Id, tenantKey, order.BuyerUserId, order.TotalAmount,
                        order.Lines.Select(line => new CommerceOrderLineV1(line.ProductId.ToString(), line.Sku, line.Quantity, line.UnitPrice,
                            string.IsNullOrEmpty(line.Uom) ? null : line.Uom)).ToArray(),
                        CorrelationId: CommerceAuditContext.CorrelationId,
                        Currency: order.Currency);
                    await PostgresCommerceOrderPersistence.AddPlacementOutboxAsync(db, placed, order.Currency, cancellationToken);
                    Notify(db, order, now, "Đơn đã được duyệt", $"Đơn {order.Id.ToString()[..8]} đã được duyệt và gửi tới Nacoms.");
                    outcome = CommerceApprovalOutcome.Placed;
                }
                else
                {
                    outcome = CommerceApprovalOutcome.Recorded;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            var view = await new PostgresCommerceOrderPersistence(dbFactory).GetOrderAsync(orderId, tenantKey, cancellationToken);
            return (outcome, view);
        });
    }

    /// <summary>
    /// Nacoms operator decides on an order in "credit_review": approve places it (OrderPlaced + payment request),
    /// refuse cancels it. Returns null when the order is not in credit review.
    /// </summary>
    public async Task<CommerceOrderView?> DecideCreditReviewAsync(Guid orderId, string tenantKey, bool approve, string reason, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var strategy = db.Database.CreateExecutionStrategy();
        var decided = await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM commerce_orders WHERE \"Id\" = {orderId} AND \"TenantKey\" = {tenantKey} FOR UPDATE", cancellationToken);
            var order = await db.Orders.Include(x => x.Lines).SingleOrDefaultAsync(x => x.Id == orderId && x.TenantKey == tenantKey, cancellationToken);
            if (order is null || order.Status != "credit_review") return false;
            order.Status = approve ? "pending" : "cancelled";
            await CommerceAuditWriter.AppendAsync(db, tenantKey, "order", orderId.ToString("D"), approve ? "order.credit_approved" : "order.credit_refused",
                [new CommerceAuditChange("status", "credit_review", order.Status), new CommerceAuditChange("reason", null, reason.Trim())], cancellationToken);
            if (approve)
            {
                var placed = new CommerceOrderPlacedV1(
                    Guid.NewGuid(), 1, now, order.Id, tenantKey, order.BuyerUserId, order.TotalAmount,
                    order.Lines.Select(line => new CommerceOrderLineV1(line.ProductId.ToString(), line.Sku, line.Quantity, line.UnitPrice,
                        string.IsNullOrEmpty(line.Uom) ? null : line.Uom)).ToArray(),
                    CorrelationId: CommerceAuditContext.CorrelationId,
                    Currency: order.Currency);
                await PostgresCommerceOrderPersistence.AddPlacementOutboxAsync(db, placed, order.Currency, cancellationToken);
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        });
        return decided ? await new PostgresCommerceOrderPersistence(dbFactory).GetOrderAsync(orderId, tenantKey, cancellationToken) : null;
    }

    public async Task<IReadOnlyList<CommerceApprovalDecision>> GetDecisionsAsync(Guid orderId, string tenantKey, CancellationToken cancellationToken = default)
    {
        tenantKey = CommerceTenantGuard.Require(tenantKey);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.OrderApprovals.AsNoTracking()
            .Where(x => x.TenantKey == tenantKey && x.OrderId == orderId)
            .OrderBy(x => x.DecidedAt)
            .Select(x => new CommerceApprovalDecision(x.ApproverUserId, x.Decision, x.Comment, x.DecidedAt))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Cancels orders that waited for approval longer than <see cref="CommerceApprovalRules.Expiry"/> and tells
    /// the person who placed them. Safe on several replicas: each order is re-checked under a row lock.
    /// </summary>
    /// <param name="tenantKeys">
    /// Tenants to scan, each in its own tenant scope, so the scan works with row-level security enforced.
    /// Null scans every tenant in one query (only possible while RLS is not enforced).
    /// </param>
    public async Task<int> ExpireOverdueAsync(DateTimeOffset now, int batchSize = 100, CancellationToken cancellationToken = default, IReadOnlyCollection<string>? tenantKeys = null)
    {
        var cutoff = now - CommerceApprovalRules.Expiry;
        var candidates = new List<(Guid Id, string TenantKey)>();
        foreach (var tenant in tenantKeys is null ? [(string?)null] : tenantKeys.Select(key => (string?)key))
        {
            using var scanScope = tenant is null ? null : His.Hope.AspNetCore.Tenancy.HisHopeTenantScope.Begin(tenant);
            await using var scan = await dbFactory.CreateDbContextAsync(cancellationToken);
            var query = scan.Orders.AsNoTracking().Where(x => x.Status == "pending_approval" && x.CreatedAt < cutoff);
            if (tenant is not null) query = query.Where(x => x.TenantKey == tenant);
            candidates.AddRange((await query.OrderBy(x => x.CreatedAt)
                    .Select(x => new { x.Id, x.TenantKey })
                    .Take(Math.Clamp(batchSize, 1, 500))
                    .ToListAsync(cancellationToken))
                .Select(x => (x.Id, x.TenantKey)));
        }
        var expired = 0;
        foreach (var candidate in candidates)
        {
            // Background work: the order's tenant scopes the change (RLS app.tenant_key, save-time tenant check).
            using var tenantScope = His.Hope.AspNetCore.Tenancy.HisHopeTenantScope.Begin(candidate.TenantKey);
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var strategy = db.Database.CreateExecutionStrategy();
            expired += await strategy.ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT 1 FROM commerce_orders WHERE \"Id\" = {candidate.Id} AND \"TenantKey\" = {candidate.TenantKey} FOR UPDATE", cancellationToken);
                var order = await db.Orders.SingleOrDefaultAsync(x => x.Id == candidate.Id && x.TenantKey == candidate.TenantKey, cancellationToken);
                if (order is null || order.Status != "pending_approval" || order.CreatedAt >= cutoff) return 0;
                await CancelAsync(db, order, "expired", cancellationToken);
                Notify(db, order, now, "Đơn hết hạn duyệt", $"Đơn {order.Id.ToString()[..8]} đã bị hủy vì chờ duyệt quá 7 ngày.");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return 1;
            });
        }
        return expired;
    }

    /// <summary>In-app notification to the person who placed the order (same transaction as the decision).</summary>
    private static void Notify(CommerceDbContext db, CommerceOrderEntity order, DateTimeOffset now, string title, string message) =>
        db.Notifications.Add(new CommerceNotificationEntity
        {
            Id = Guid.NewGuid(), TenantKey = order.TenantKey, UserId = order.BuyerUserId, Title = title, Message = message, CreatedAt = now,
        });

    private static async Task CancelAsync(CommerceDbContext db, CommerceOrderEntity order, string reason, CancellationToken cancellationToken)
    {
        order.Status = "cancelled";
        order.ApprovalStatus = CommerceApprovalStatuses.Rejected;
        await CommerceAuditWriter.AppendAsync(db, order.TenantKey, "order", order.Id.ToString("D"), "order.approval_" + reason,
            [new CommerceAuditChange("status", "pending_approval", "cancelled")], cancellationToken);
    }
}
