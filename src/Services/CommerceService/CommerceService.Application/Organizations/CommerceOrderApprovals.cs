using His.Hope.CommerceService.Application.Orders;

namespace His.Hope.CommerceService.Application.Organizations;

public static class CommerceApprovalStatuses
{
    public const string NotRequired = "not_required";
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

/// <summary>Outcome of one approver's decision.</summary>
public enum CommerceApprovalOutcome
{
    /// <summary>Recorded; more approvers are needed.</summary>
    Recorded,
    /// <summary>Last approval given: the order is placed (OrderPlaced published).</summary>
    Placed,
    /// <summary>Rejected: the order is cancelled.</summary>
    Rejected,
    NotFound,
    /// <summary>The order is not waiting for approval (already decided, cancelled, ...).</summary>
    NotPending,
    /// <summary>The person who placed the order cannot approve it.</summary>
    OwnOrder,
    /// <summary>This approver already decided on this order.</summary>
    AlreadyDecided,
    /// <summary>Waited longer than <see cref="CommerceApprovalRules.Expiry"/>: cancelled instead.</summary>
    Expired,
}

public sealed record CommerceApprovalDecision(string ApproverUserId, string Decision, string Comment, DateTimeOffset DecidedAt);

/// <summary>Section 6 of docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md.</summary>
public static class CommerceApprovalRules
{
    public static readonly TimeSpan Expiry = TimeSpan.FromDays(7);

    /// <summary>
    /// Approvers needed before an order of <paramref name="total"/> is placed: 1 above the buyer's spending
    /// limit or the company's approval threshold, 2 above the company's second threshold.
    /// </summary>
    public static int RequiredApprovals(decimal total, BuyerOrganizationSnapshot organization, decimal? spendingLimit)
    {
        var required = 0;
        if (spendingLimit is { } limit && total > limit) required = 1;
        if (organization.ApprovalThreshold is { } first && total > first) required = Math.Max(required, 1);
        if (organization.SecondApprovalThreshold is { } second && total > second) required = 2;
        return required;
    }
}

/// <summary>Placing an order that waits for approval, and recording approvers' decisions.</summary>
public interface ICommerceOrderApprovalPersistence
{
    /// <summary>
    /// Records an approval or rejection. The last required approval moves the order to "pending" and writes
    /// Commerce.OrderPlaced.v1 and the payment request to the outbox in the same transaction.
    /// </summary>
    Task<(CommerceApprovalOutcome Outcome, CommerceOrderView? Order)> DecideAsync(
        Guid orderId,
        string tenantKey,
        Guid organizationId,
        string approverUserId,
        bool approve,
        string comment,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommerceApprovalDecision>> GetDecisionsAsync(Guid orderId, string tenantKey, CancellationToken cancellationToken = default);
}
