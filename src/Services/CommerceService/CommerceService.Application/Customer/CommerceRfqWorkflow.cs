using His.Hope.CommerceService.Application.Orders;

namespace His.Hope.CommerceService.Application.Customer;

public interface ICommerceRfqWorkflow
{
    Task<CommerceRfqSnapshot?> CreateAsync(
        string tenantKey,
        string buyerUserId,
        string message,
        IReadOnlyList<CommerceRfqLineSnapshot> lines,
        CancellationToken cancellationToken = default,
        Guid? rfqId = null,
        Guid? organizationId = null);

    /// <summary>One page of RFQs in a scope (company / person / personal-only).</summary>
    Task<IReadOnlyList<CommerceRfqSnapshot>> GetScopedPageAsync(string tenantKey, CommerceRecordScope scope, int skip, int take, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommerceRfqSnapshot>> GetManyAsync(
        string tenantKey,
        string? buyerUserId = null,
        CancellationToken cancellationToken = default);

    Task<CommerceRfqSnapshot?> GetAsync(Guid id, string tenantKey, CancellationToken cancellationToken = default);

    /// <summary>One page of RFQs, newest first.</summary>
    Task<IReadOnlyList<CommerceRfqSnapshot>> GetPageAsync(
        string tenantKey,
        string? buyerUserId,
        int skip,
        int take,
        CancellationToken cancellationToken = default);

    Task<CommerceRfqSnapshot?> RespondAsync(
        Guid id,
        string tenantKey,
        string status,
        decimal quotedTotal,
        string operatorNotes,
        CancellationToken cancellationToken = default);

    /// <summary>Operator: sends a quote that stays open until <paramref name="validUntil"/> (default 14 days).</summary>
    async Task<CommerceRfqSnapshot?> RespondAsync(
        Guid id,
        string tenantKey,
        string status,
        decimal quotedTotal,
        string operatorNotes,
        DateTimeOffset? validUntil,
        CancellationToken cancellationToken = default) =>
        await RespondAsync(id, tenantKey, status, quotedTotal, operatorNotes, cancellationToken);

    /// <summary>
    /// Operator: quotes a unit price per line; the quoted total is the sum of the lines (rounded to the currency).
    /// Every line must be priced. Null <paramref name="linePrices"/> quotes a total only, as before.
    /// </summary>
    Task<CommerceRfqSnapshot?> RespondWithLinePricesAsync(
        Guid id,
        string tenantKey,
        string status,
        decimal quotedTotal,
        string operatorNotes,
        DateTimeOffset? validUntil,
        IReadOnlyDictionary<Guid, decimal>? linePrices,
        string currency,
        CancellationToken cancellationToken = default) =>
        RespondAsync(id, tenantKey, status, quotedTotal, operatorNotes, validUntil, cancellationToken);

    /// <summary>Buyer: accepts or rejects an open quote.</summary>
    Task<CommerceRfqSnapshot?> DecideAsync(Guid id, string tenantKey, string buyerUserId, string decision, CancellationToken cancellationToken = default) =>
        Task.FromResult<CommerceRfqSnapshot?>(null);
}

public sealed class CommerceRfqWorkflow(
    ICommerceRfqPersistence rfqPersistence,
    ICommerceCatalogPersistence catalogPersistence) : ICommerceRfqWorkflow
{
    public async Task<CommerceRfqSnapshot?> CreateAsync(
        string tenantKey,
        string buyerUserId,
        string message,
        IReadOnlyList<CommerceRfqLineSnapshot> lines,
        CancellationToken cancellationToken = default,
        Guid? rfqId = null,
        Guid? organizationId = null)
    {
        if (rfqId is { } replayId &&
            await rfqPersistence.GetRfqAsync(replayId, tenantKey, cancellationToken) is { } replay &&
            string.Equals(replay.BuyerUserId, buyerUserId, StringComparison.Ordinal))
            return replay;

        if (lines.Count == 0)
            return null;

        var products = await catalogPersistence.GetProductsAsync(tenantKey, cancellationToken);
        var productIds = products.Select(product => product.Id).ToHashSet();
        var sanitized = lines
            .Where(line => line.Quantity > 0 && productIds.Contains(line.ProductId))
            .Select(line => line with { Quantity = Math.Min(line.Quantity, 999999) })
            .ToArray();
        if (sanitized.Length == 0)
            return null;

        var rfq = new CommerceRfqSnapshot(
            rfqId ?? Guid.NewGuid(),
            tenantKey,
            buyerUserId,
            "submitted",
            message.Trim(),
            null,
            null,
            DateTimeOffset.UtcNow,
            null,
            sanitized,
            OrganizationId: organizationId);
        await rfqPersistence.SaveRfqAsync(rfq, cancellationToken);
        return rfq;
    }

    public Task<IReadOnlyList<CommerceRfqSnapshot>> GetScopedPageAsync(string tenantKey, CommerceRecordScope scope, int skip, int take, CancellationToken cancellationToken = default) =>
        rfqPersistence.GetRfqsScopedPageAsync(tenantKey, scope, skip, take, cancellationToken);

    public Task<IReadOnlyList<CommerceRfqSnapshot>> GetPageAsync(
        string tenantKey,
        string? buyerUserId,
        int skip,
        int take,
        CancellationToken cancellationToken = default) =>
        rfqPersistence.GetRfqsPageAsync(tenantKey, buyerUserId, skip, take, cancellationToken);

    public Task<IReadOnlyList<CommerceRfqSnapshot>> GetManyAsync(
        string tenantKey,
        string? buyerUserId = null,
        CancellationToken cancellationToken = default) =>
        rfqPersistence.GetRfqsAsync(tenantKey, buyerUserId, cancellationToken);

    public Task<CommerceRfqSnapshot?> GetAsync(Guid id, string tenantKey, CancellationToken cancellationToken = default) =>
        rfqPersistence.GetRfqAsync(id, tenantKey, cancellationToken);

    public Task<CommerceRfqSnapshot?> RespondAsync(
        Guid id,
        string tenantKey,
        string status,
        decimal quotedTotal,
        string operatorNotes,
        CancellationToken cancellationToken = default) =>
        rfqPersistence.UpdateRfqAsync(id, tenantKey, status, quotedTotal, operatorNotes, cancellationToken);

    public static readonly TimeSpan DefaultQuoteValidity = TimeSpan.FromDays(14);

    public Task<CommerceRfqSnapshot?> RespondAsync(
        Guid id,
        string tenantKey,
        string status,
        decimal quotedTotal,
        string operatorNotes,
        DateTimeOffset? validUntil,
        CancellationToken cancellationToken = default) =>
        RespondWithLinePricesAsync(id, tenantKey, status, quotedTotal, operatorNotes, validUntil, null, "VND", cancellationToken);

    public async Task<CommerceRfqSnapshot?> RespondWithLinePricesAsync(
        Guid id,
        string tenantKey,
        string status,
        decimal quotedTotal,
        string operatorNotes,
        DateTimeOffset? validUntil,
        IReadOnlyDictionary<Guid, decimal>? linePrices,
        string currency,
        CancellationToken cancellationToken = default)
    {
        if (linePrices is not null)
        {
            var existing = await rfqPersistence.GetRfqAsync(id, tenantKey, cancellationToken);
            if (existing is null) return null;
            if (existing.Lines.Any(line => !linePrices.TryGetValue(line.ProductId, out var price) || price < 0))
                throw new CommerceQuoteException("line_price_required");
            // Unit prices are stored rounded to the currency, so the order made from the quote totals exactly the quote.
            linePrices = existing.Lines.ToDictionary(line => line.ProductId, line => Pricing.CommercePricing.Round(linePrices[line.ProductId], currency));
            quotedTotal = existing.Lines.Sum(line => linePrices[line.ProductId] * line.Quantity);
        }
        var rfq = await rfqPersistence.UpdateRfqQuoteAsync(id, tenantKey, status, quotedTotal, operatorNotes, linePrices, cancellationToken);
        if (rfq is null || !string.Equals(rfq.Status, "quoted", StringComparison.Ordinal))
            return rfq;
        var until = validUntil ?? DateTimeOffset.UtcNow.Add(DefaultQuoteValidity);
        await rfqPersistence.SetRfqValidityAsync(id, tenantKey, until, cancellationToken);
        return rfq with { ValidUntil = until };
    }

    public Task<CommerceRfqSnapshot?> DecideAsync(Guid id, string tenantKey, string buyerUserId, string decision, CancellationToken cancellationToken = default)
    {
        var normalized = decision.Trim().ToLowerInvariant() switch
        {
            "accept" or "accepted" => "accepted",
            "reject" or "rejected" => "rejected",
            _ => null,
        };
        return normalized is null
            ? Task.FromResult<CommerceRfqSnapshot?>(null)
            : rfqPersistence.DecideRfqAsync(id, tenantKey, buyerUserId, normalized, DateTimeOffset.UtcNow, cancellationToken);
    }
}

/// <summary>A quote request the API answers with 400 and <see cref="ErrorCode"/>.</summary>
public sealed class CommerceQuoteException(string errorCode) : Exception(errorCode)
{
    public string ErrorCode { get; } = errorCode;
}
