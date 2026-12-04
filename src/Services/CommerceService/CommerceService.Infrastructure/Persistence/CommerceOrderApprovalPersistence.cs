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
                outcome = CommerceApprovalOutcome.Rejected;
            }
            else
            {
                var approvals = 1 + await db.OrderApprovals.CountAsync(
                    x => x.TenantKey == tenantKey && x.OrderId == orderId && x.Decision == CommerceApprovalStatuses.Approved, cancellationToken);
                await CommerceAuditWriter.AppendAsync(db, tenantKey, "order", orderId.ToString("D"), "order.approval_given",
                    [new CommerceAuditChange("approvals", approvals - 1, approvals), new CommerceAuditChange("comment", null, comment.Trim())], cancellationToken);
                if (approvals >= order.RequiredApprovals)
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

    private static async Task CancelAsync(CommerceDbContext db, CommerceOrderEntity order, string reason, CancellationToken cancellationToken)
    {
        order.Status = "cancelled";
        order.ApprovalStatus = CommerceApprovalStatuses.Rejected;
        await CommerceAuditWriter.AppendAsync(db, order.TenantKey, "order", order.Id.ToString("D"), "order.approval_" + reason,
            [new CommerceAuditChange("status", "pending_approval", "cancelled")], cancellationToken);
    }
}
