using His.Hope.Contracts.Commerce;

namespace His.Hope.CommerceService.Application.Orders;

public sealed record CommerceOrderSnapshot(
    Guid Id,
    string TenantKey,
    string BuyerUserId,
    string Status,
    decimal TotalAmount,
    DateTimeOffset CreatedAt,
    IReadOnlyList<CommerceOrderLineSnapshot> Lines,
    string Currency = "VND",
    decimal VatRate = 0,
    decimal VatAmount = 0,
    CommerceOrderPurchaseDetails? Purchase = null,
    Guid? OrganizationId = null,
    int RequiredApprovals = 0,
    CommerceOrderDelivery? Delivery = null);

/// <summary>
/// Shipping and payment the buyer saw and accepted at checkout: the fee is included in TotalAmount; TermsVersion is
/// the version of the storefront terms and policies in force when the order was placed.
/// </summary>
public sealed record CommerceOrderDelivery(decimal ShippingFee, string Province, string PaymentMethod, string TermsVersion)
{
    public static CommerceOrderDelivery None { get; } = new(0m, "", "", "");
}

/// <summary>
/// Operator list filters. <paramref name="Search"/> matches the start of the order id (the 8-character code shown
/// in the apps), a PO number (contains, any case) or the exact buyer user id. Dates are on CreatedAt, To exclusive.
/// </summary>
public sealed record CommerceOrderFilter(string? Status = null, string? Search = null, DateTimeOffset? From = null, DateTimeOffset? To = null)
{
    public static CommerceOrderFilter None { get; } = new();

    public bool Matches(CommerceOrderView order)
    {
        if (!string.IsNullOrWhiteSpace(Status) && !string.Equals(order.Status, Status, StringComparison.OrdinalIgnoreCase)) return false;
        if (From is { } from && order.CreatedAt < from) return false;
        if (To is { } to && order.CreatedAt >= to) return false;
        if (string.IsNullOrWhiteSpace(Search)) return true;
        var term = Search.Trim();
        return order.Id.ToString("D").StartsWith(term, StringComparison.OrdinalIgnoreCase) ||
               (order.Purchase?.PoNumber ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(order.BuyerUserId, term, StringComparison.Ordinal);
    }
}

/// <summary>Which orders / RFQs a list shows: one company's, or one person's own.</summary>
/// <param name="PersonalOnly">With <paramref name="BuyerUserId"/>: only the person's personal (no company) records.</param>
public sealed record CommerceRecordScope(string? BuyerUserId, Guid? OrganizationId, bool PersonalOnly)
{
    public static CommerceRecordScope Everything { get; } = new(null, null, false);

    public bool Includes(string buyerUserId, Guid? organizationId) =>
        (OrganizationId is null || organizationId == OrganizationId) &&
        (BuyerUserId is null || OrganizationId is not null || buyerUserId == BuyerUserId) &&
        (!PersonalOnly || organizationId is null);
}

/// <summary>
/// What the buyer's company needs on the order: their purchase order number, where to deliver,
/// and a note for the factory. Snapshotted on the order, so later profile edits do not change it.
/// </summary>
public sealed record CommerceOrderPurchaseDetails(string PoNumber, string DeliveryAddress, string Note)
{
    public static CommerceOrderPurchaseDetails Empty { get; } = new("", "", "");
}

/// <summary>Factory-side progress of an order, separate from the commercial status operators manage.</summary>
public static class CommerceFulfillmentStatuses
{
    public const string AwaitingAllocation = "awaiting_allocation";
    public const string Allocated = "allocated";
    public const string AllocationFailed = "allocation_failed";
}

public sealed record CommerceOrderLineSnapshot(
    Guid ProductId,
    string Sku,
    string Name,
    int Quantity,
    decimal UnitPrice,
    string? Uom = null);

public sealed record CommerceProductSnapshot(
    Guid Id,
    string TenantKey,
    string Sku,
    string Name,
    string Description,
    decimal UnitPrice,
    decimal WholesaleUnitPrice,
    int MinOrderQty,
    bool SupportsPrivateLabel,
    bool SupportsExport,
    string Category = "",
    string PackSize = "",
    string ImageUrl = "",
    IReadOnlyList<string>? GalleryImageUrls = null,
    bool IsActive = true,
    string SalesUomCode = "",
    uint Version = 0,
    CommerceFoodLabel? FoodLabel = null);

/// <summary>
/// What the food label and product file say (Nghị định 43/2017 and 111/2021 on labelling; Nghị định 15/2018 on
/// self-declared products): shown to buyers exactly as entered by Nacoms from the real label.
/// </summary>
public sealed record CommerceFoodLabel(
    string Ingredients = "",
    string NetContent = "",
    string ShelfLife = "",
    string Storage = "",
    string Usage = "",
    string Origin = "",
    string Manufacturer = "",
    string FoodSafetyDeclaration = "",
    string Allergens = "")
{
    public const int MaxFieldLength = 1000;

    public CommerceFoodLabel Trimmed() => new(
        Cut(Ingredients), Cut(NetContent), Cut(ShelfLife), Cut(Storage), Cut(Usage), Cut(Origin), Cut(Manufacturer),
        Cut(FoodSafetyDeclaration), Cut(Allergens));

    /// <summary>The fields a pre-packaged food label must carry that are still empty.</summary>
    public IReadOnlyList<string> MissingRequired() =>
        new (string Name, string Value)[]
        {
            ("ingredients", Ingredients), ("netContent", NetContent), ("shelfLife", ShelfLife), ("storage", Storage),
            ("origin", Origin), ("manufacturer", Manufacturer), ("foodSafetyDeclaration", FoodSafetyDeclaration),
        }.Where(f => string.IsNullOrWhiteSpace(f.Value)).Select(f => f.Name).ToArray();

    private static string Cut(string? value)
    {
        var text = (value ?? "").Trim();
        return text.Length > MaxFieldLength ? text[..MaxFieldLength] : text;
    }
}

/// <summary>Read-only copy of a Manufacturing product master row (source of truth: ManufacturingService).</summary>
public sealed record CommerceManufacturingProductSnapshot(
    string TenantKey,
    string Sku,
    Guid ManufacturingProductId,
    string Name,
    string BaseUomCode,
    bool Active,
    DateTimeOffset UpdatedAt);

public sealed record CommerceCartSnapshot(
    string TenantKey,
    string UserId,
    IReadOnlyList<CommerceCartLineSnapshot> Lines);

public sealed record CommerceCartLineSnapshot(Guid ProductId, int Quantity);

public sealed record CommerceProfileSnapshot(
    string TenantKey,
    string UserId,
    string DisplayName,
    string Email,
    string Phone,
    string CompanyName,
    string PriceTier,
    string TaxCode = "",
    string CompanyAddress = "");

public sealed record CommerceNotificationSnapshot(
    Guid Id,
    string TenantKey,
    string UserId,
    string Title,
    string Message,
    DateTimeOffset CreatedAt,
    bool IsRead);

public sealed record CommerceRfqSnapshot(
    Guid Id,
    string TenantKey,
    string BuyerUserId,
    string Status,
    string Message,
    decimal? QuotedTotal,
    string? OperatorNotes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RespondedAt,
    IReadOnlyList<CommerceRfqLineSnapshot> Lines,
    DateTimeOffset? ValidUntil = null,
    DateTimeOffset? BuyerDecidedAt = null,
    Guid? OrganizationId = null,
    uint Version = 0,
    Guid? OrderId = null)
{
    /// <summary>Every line has a quoted unit price, so the accepted quote can become an order at those prices.</summary>
    public bool HasLinePrices => Lines.Count > 0 && Lines.All(line => line.QuotedUnitPrice is not null);
}

/// <param name="QuotedUnitPrice">Operator's price for one unit of this line (same VAT basis as catalog prices).</param>
public sealed record CommerceRfqLineSnapshot(Guid ProductId, int Quantity, string? Notes, decimal? QuotedUnitPrice = null);

public sealed record CommerceOrderView(
    Guid Id,
    string TenantKey,
    string BuyerUserId,
    string Status,
    decimal TotalAmount,
    DateTimeOffset CreatedAt,
    IReadOnlyList<CommerceOrderLineSnapshot> Lines,
    string FulfillmentStatus = "",
    string? FulfillmentReason = null,
    DateTimeOffset? FulfillmentUpdatedAt = null,
    string Currency = "VND",
    decimal VatRate = 0,
    decimal VatAmount = 0,
    CommerceOrderPurchaseDetails? Purchase = null,
    Guid? OrganizationId = null,
    int RequiredApprovals = 0,
    string ApprovalStatus = "not_required",
    CommerceOrderDelivery? Delivery = null);

/// <summary>
/// What placing an order changes besides the order itself: the buyer's cart is emptied (checkout) or the quote
/// it came from is linked to it (<paramref name="RfqId"/>), and the buyer is notified.
/// </summary>
public sealed record CommerceOrderPlacementEffects(string? CartOwnerKey, CommerceNotificationSnapshot? Notification, Guid? RfqId = null);

public interface ICommerceOrderPersistence
{
    Task SaveOrderAndOutboxAsync(
        CommerceOrderSnapshot order,
        CommerceOrderPlacedV1 @event,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a new order and applies <paramref name="effects"/> in the same transaction, so an order is never
    /// placed while its cart stays full (a second checkout would order it again). Applied only when the order is new.
    /// </summary>
    Task SaveOrderAndOutboxAsync(
        CommerceOrderSnapshot order,
        CommerceOrderPlacedV1 @event,
        CommerceOrderPlacementEffects effects,
        CancellationToken cancellationToken = default) =>
        SaveOrderAndOutboxAsync(order, @event, cancellationToken);

    Task<IReadOnlyList<CommerceOrderView>> GetOrdersAsync(
        string tenantKey,
        string? buyerUserId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of orders, newest first. The default reads everything and pages in memory; the
    /// PostgreSQL adapter pages in the database.
    /// </summary>
    async Task<IReadOnlyList<CommerceOrderView>> GetOrdersPageAsync(
        string tenantKey,
        string? buyerUserId,
        int skip,
        int take,
        CancellationToken cancellationToken = default) =>
        (await GetOrdersAsync(tenantKey, buyerUserId, cancellationToken)).Skip(skip).Take(take).ToArray();

    /// <summary>One page of orders in a scope (company / person / personal-only), newest first.</summary>
    async Task<IReadOnlyList<CommerceOrderView>> GetOrdersScopedPageAsync(
        string tenantKey,
        CommerceRecordScope scope,
        int skip,
        int take,
        CancellationToken cancellationToken = default) =>
        (await GetOrdersAsync(tenantKey, null, cancellationToken))
            .Where(order => scope.Includes(order.BuyerUserId, order.OrganizationId)).Skip(skip).Take(take).ToArray();

    /// <summary>One page of orders in a scope that match <paramref name="filter"/>, newest first.</summary>
    async Task<IReadOnlyList<CommerceOrderView>> GetOrdersFilteredPageAsync(
        string tenantKey,
        CommerceRecordScope scope,
        CommerceOrderFilter filter,
        int skip,
        int take,
        CancellationToken cancellationToken = default) =>
        (await GetOrdersAsync(tenantKey, null, cancellationToken))
            .Where(order => scope.Includes(order.BuyerUserId, order.OrganizationId) && filter.Matches(order))
            .Skip(skip).Take(take).ToArray();

    Task<CommerceOrderView?> GetOrderAsync(
        Guid orderId,
        string tenantKey,
        CancellationToken cancellationToken = default);

    Task<CommerceOrderView?> UpdateOrderStatusAsync(
        Guid orderId,
        string tenantKey,
        string status,
        string expectedCurrentStatus,
        string? actorUserId = null,
        CancellationToken cancellationToken = default);
}

public interface ICommerceCatalogPersistence
{
    /// <summary>Products buyers can see and order (active only).</summary>
    Task<IReadOnlyList<CommerceProductSnapshot>> GetProductsAsync(string tenantKey, CancellationToken cancellationToken = default);

    /// <summary>Every product of the tenant, including inactive ones (operator catalog management, seeding).</summary>
    Task<IReadOnlyList<CommerceProductSnapshot>> GetAllProductsAsync(string tenantKey, CancellationToken cancellationToken = default) =>
        GetProductsAsync(tenantKey, cancellationToken);

    Task SaveProductsAsync(IReadOnlyList<CommerceProductSnapshot> products, CancellationToken cancellationToken = default);
}

/// <summary>Applies Manufacturing facts (product master, allocation results) to Commerce state.</summary>
public interface ICommerceManufacturingSync
{
    Task<IReadOnlyList<CommerceManufacturingProductSnapshot>> GetManufacturingProductsAsync(string tenantKey, CancellationToken cancellationToken = default);

    /// <summary>Upserts the mirror row; a retired factory product also deactivates the Commerce product with that SKU.</summary>
    Task ApplyProductChangedAsync(CommerceManufacturingProductSnapshot product, CancellationToken cancellationToken = default);

    /// <summary>Records the factory outcome on the order and returns the order (null when unknown).</summary>
    Task<CommerceOrderView?> ApplyAllocationResultAsync(string tenantKey, Guid orderId, string fulfillmentStatus, string? reason, DateTimeOffset occurredAt, CancellationToken cancellationToken = default);
}

public interface ICommerceCartPersistence
{
    Task<CommerceCartSnapshot> GetCartAsync(
        string tenantKey,
        string userId,
        CancellationToken cancellationToken = default);

    Task SaveCartAsync(
        CommerceCartSnapshot cart,
        CancellationToken cancellationToken = default);
}

public interface ICommerceProfilePersistence
{
    Task<CommerceProfileSnapshot> GetProfileAsync(
        string tenantKey,
        string userId,
        string fallbackEmail,
        CancellationToken cancellationToken = default);

    Task SaveProfileAsync(
        CommerceProfileSnapshot profile,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Operator view: buyer profiles of a tenant, newest change first, optionally filtered by a
    /// case-insensitive search over name, email and company. Adapters without storage list none.
    /// </summary>
    Task<IReadOnlyList<CommerceProfileSnapshot>> ListProfilesAsync(
        string tenantKey,
        string? search,
        int skip,
        int take,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CommerceProfileSnapshot>>([]);
}

public interface ICommerceNotificationPersistence
{
    Task<IReadOnlyList<CommerceNotificationSnapshot>> GetNotificationsAsync(string tenantKey, string userId, CancellationToken cancellationToken = default);
    Task SaveNotificationAsync(CommerceNotificationSnapshot notification, CancellationToken cancellationToken = default);
    Task MarkAsReadAsync(Guid id, string tenantKey, string userId, CancellationToken cancellationToken = default);
}

public interface ICommerceRfqPersistence
{
    Task SaveRfqAsync(CommerceRfqSnapshot rfq, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommerceRfqSnapshot>> GetRfqsAsync(string tenantKey, string? buyerUserId = null, CancellationToken cancellationToken = default);
    /// <summary>One page of RFQs, newest first (see <see cref="ICommerceOrderPersistence.GetOrdersPageAsync"/>).</summary>
    async Task<IReadOnlyList<CommerceRfqSnapshot>> GetRfqsPageAsync(string tenantKey, string? buyerUserId, int skip, int take, CancellationToken cancellationToken = default) =>
        (await GetRfqsAsync(tenantKey, buyerUserId, cancellationToken)).Skip(skip).Take(take).ToArray();
    Task<CommerceRfqSnapshot?> GetRfqAsync(Guid id, string tenantKey, CancellationToken cancellationToken = default);
    Task<CommerceRfqSnapshot?> UpdateRfqAsync(Guid id, string tenantKey, string status, decimal quotedTotal, string operatorNotes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Like <see cref="UpdateRfqAsync"/>, also storing a unit price per line (by product) in the same transaction.
    /// Adapters without line storage keep only the total.
    /// </summary>
    Task<CommerceRfqSnapshot?> UpdateRfqQuoteAsync(Guid id, string tenantKey, string status, decimal quotedTotal, string operatorNotes,
        IReadOnlyDictionary<Guid, decimal>? linePrices, CancellationToken cancellationToken = default) =>
        UpdateRfqAsync(id, tenantKey, status, quotedTotal, operatorNotes, cancellationToken);

    /// <summary>One page of RFQs in a scope, newest first.</summary>
    async Task<IReadOnlyList<CommerceRfqSnapshot>> GetRfqsScopedPageAsync(string tenantKey, CommerceRecordScope scope, int skip, int take, CancellationToken cancellationToken = default) =>
        (await GetRfqsAsync(tenantKey, null, cancellationToken))
            .Where(rfq => scope.Includes(rfq.BuyerUserId, rfq.OrganizationId)).Skip(skip).Take(take).ToArray();

    /// <summary>Sets how long a quote stays open. Adapters without storage keep none.</summary>
    Task SetRfqValidityAsync(Guid id, string tenantKey, DateTimeOffset? validUntil, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// The buyer accepts or rejects a quote that is still open. Returns null when the RFQ is not
    /// the buyer's, is not quoted, or the quote has expired.
    /// </summary>
    Task<CommerceRfqSnapshot?> DecideRfqAsync(Guid id, string tenantKey, string buyerUserId, string decision, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        Task.FromResult<CommerceRfqSnapshot?>(null);
}
