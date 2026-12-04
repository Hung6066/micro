using His.Hope.CommerceService.Application.Pricing;

namespace His.Hope.CommerceService.Application.Orders;

public sealed class CommerceOrderAggregate
{
    private CommerceOrderAggregate(CommerceOrderSnapshot snapshot) => Snapshot = snapshot;

    public CommerceOrderSnapshot Snapshot { get; }

    public static CommerceOrderAggregate? Create(
        string tenantKey,
        string buyerUserId,
        CommerceCartSnapshot cart,
        CommerceProfileSnapshot profile,
        IReadOnlyList<CommerceProductSnapshot> products,
        DateTimeOffset? createdAt = null,
        Guid? orderId = null,
        CommercePricingPolicy? pricing = null,
        CommerceOrderPurchaseDetails? purchase = null,
        Guid? organizationId = null,
        Func<decimal, int>? requiredApprovals = null,
        IReadOnlyDictionary<Guid, decimal>? agreedUnitPrices = null)
    {
        var policy = (pricing ?? CommercePricingPolicy.Default).Normalize();
        if (string.IsNullOrWhiteSpace(tenantKey) ||
            string.IsNullOrWhiteSpace(buyerUserId) ||
            cart.Lines.Count == 0)
            return null;

        var productsById = products
            .Where(product => string.Equals(product.TenantKey, tenantKey, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(product => product.Id);
        var lines = cart.Lines
            .Where(line => line.Quantity > 0 && productsById.ContainsKey(line.ProductId))
            .Select(line =>
            {
                var product = productsById[line.ProductId];
                // A price agreed in an accepted quote replaces the tier price for that product.
                var unitPrice = agreedUnitPrices is not null && agreedUnitPrices.TryGetValue(product.Id, out var agreed)
                    ? CommercePricing.Round(agreed, policy.Currency)
                    : CommercePricing.ResolveUnitPrice(product.UnitPrice, product.WholesaleUnitPrice, profile.PriceTier, policy.Currency);
                return new CommerceOrderLineSnapshot(
                    product.Id,
                    product.Sku,
                    product.Name,
                    line.Quantity,
                    unitPrice,
                    string.IsNullOrWhiteSpace(product.SalesUomCode) ? null : product.SalesUomCode);
            })
            .ToArray();

        if (lines.Length == 0)
            return null;

        var amounts = CommercePricing.Amounts(lines.Sum(line => line.UnitPrice * line.Quantity), policy);
        // Approval is decided on the final total (after tier pricing and VAT).
        var approvals = requiredApprovals?.Invoke(amounts.Total) ?? 0;
        var snapshot = new CommerceOrderSnapshot(
            orderId ?? Guid.NewGuid(),
            tenantKey,
            buyerUserId,
            approvals > 0 ? "pending_approval" : "pending",
            amounts.Total,
            createdAt ?? DateTimeOffset.UtcNow,
            lines,
            policy.Currency,
            policy.VatRate,
            amounts.Vat,
            purchase ?? CommerceOrderPurchaseDetails.Empty,
            organizationId,
            approvals);

        return new CommerceOrderAggregate(snapshot);
    }

    /// <summary>
    /// The first cart line ordered below its product's minimum order quantity, or null. The
    /// catalog validates MinOrderQty; an order must honour it too, not only the cart UI.
    /// </summary>
    public static CommerceProductSnapshot? FindBelowMinimumOrderQuantity(
        string tenantKey,
        CommerceCartSnapshot cart,
        IReadOnlyList<CommerceProductSnapshot> products)
    {
        var productsById = products
            .Where(product => string.Equals(product.TenantKey, tenantKey, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(product => product.Id);
        foreach (var line in cart.Lines)
        {
            if (line.Quantity > 0 &&
                productsById.TryGetValue(line.ProductId, out var product) &&
                line.Quantity < Math.Max(product.MinOrderQty, 1))
                return product;
        }
        return null;
    }

    public bool CanTransitionTo(string requestedStatus) =>
        CommerceOrderStatusPolicy.CanTransition(Snapshot.Status, requestedStatus);
}
