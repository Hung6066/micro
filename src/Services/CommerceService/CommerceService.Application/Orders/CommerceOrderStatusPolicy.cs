namespace His.Hope.CommerceService.Application.Orders;

public static class CommerceOrderStatusPolicy
{
    public static bool CanTransition(string currentStatus, string requestedStatus)
    {
        var current = Normalize(currentStatus);
        var requested = Normalize(requestedStatus);

        return current switch
        {
            // Waiting for the buyer company's approvers: approved → pending, rejected/expired → cancelled.
            "pending_approval" => requested is "pending_approval" or "pending" or "credit_review" or "cancelled",
            // Over the credit limit (or overdue): a Nacoms operator approves (pending) or refuses (cancelled).
            "credit_review" => requested is "credit_review" or "pending" or "cancelled",
            "pending" => requested is "pending" or "confirmed" or "cancelled",
            "confirmed" => requested is "confirmed" or "shipped" or "cancelled",
            "shipped" => requested == "shipped",
            "cancelled" => requested == "cancelled",
            _ => false
        };
    }

    /// <summary>
    /// Operators may cancel an order that waits for the buyer's approval, but never approve it on the
    /// buyer's behalf.
    /// </summary>
    public static bool CanOperatorTransition(string currentStatus, string requestedStatus) =>
        CanTransition(currentStatus, requestedStatus) &&
        !(Normalize(currentStatus) is "pending_approval" or "credit_review" && Normalize(requestedStatus) is "pending" or "credit_review");

    public static string Normalize(string status) => status.Trim().ToLowerInvariant();
}
