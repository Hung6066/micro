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

    public async Task<CommerceRfqSnapshot?> RespondAsync(
        Guid id,
        string tenantKey,
        string status,
        decimal quotedTotal,
        string operatorNotes,
        DateTimeOffset? validUntil,
        CancellationToken cancellationToken = default)
    {
        var rfq = await rfqPersistence.UpdateRfqAsync(id, tenantKey, status, quotedTotal, operatorNotes, cancellationToken);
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
