using His.Hope.CommerceService.Application.Orders;

namespace His.Hope.CommerceService.Application.Customer;

public interface ICommerceCustomerWorkflow
{
    Task<CommerceCartSnapshot> GetCartAsync(string tenantKey, string userId, CancellationToken cancellationToken = default);

    Task<CommerceCartSnapshot> UpdateCartAsync(
        string tenantKey,
        string userId,
        IReadOnlyList<CommerceCartLineSnapshot> lines,
        CancellationToken cancellationToken = default);

    Task<CommerceProfileSnapshot> GetProfileAsync(
        string tenantKey,
        string userId,
        string fallbackEmail,
        CancellationToken cancellationToken = default);

    Task<CommerceProfileSnapshot> UpdateProfileAsync(
        string tenantKey,
        string userId,
        string fallbackEmail,
        string displayName,
        string phone,
        string companyName,
        CancellationToken cancellationToken = default,
        string? taxCode = null,
        string? companyAddress = null);

    /// <summary>Operator-only: sets a buyer's price tier. Returns null for an unknown tier.</summary>
    Task<CommerceProfileSnapshot?> SetPriceTierAsync(
        string tenantKey,
        string userId,
        string priceTier,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommerceNotificationSnapshot>> GetNotificationsAsync(
        string tenantKey,
        string userId,
        CancellationToken cancellationToken = default);

    Task MarkNotificationAsReadAsync(
        Guid notificationId,
        string tenantKey,
        string userId,
        CancellationToken cancellationToken = default);
}

public sealed partial class CommerceCustomerWorkflow
{
    /// <summary>B2B orders are pallets, not handfuls: the old 999 cap silently cut real orders.</summary>
    public const int MaxCartLineQuantity = 100_000;
}

public sealed partial class CommerceCustomerWorkflow(
    ICommerceCartPersistence cartPersistence,
    ICommerceProfilePersistence profilePersistence,
    ICommerceNotificationPersistence notificationPersistence) : ICommerceCustomerWorkflow
{
    public Task<CommerceCartSnapshot> GetCartAsync(string tenantKey, string userId, CancellationToken cancellationToken = default) =>
        cartPersistence.GetCartAsync(tenantKey, userId, cancellationToken);

    public async Task<CommerceCartSnapshot> UpdateCartAsync(
        string tenantKey,
        string userId,
        IReadOnlyList<CommerceCartLineSnapshot> lines,
        CancellationToken cancellationToken = default)
    {
        var sanitized = lines
            .Where(line => line.Quantity > 0)
            .Select(line => line with { Quantity = Math.Min(line.Quantity, MaxCartLineQuantity) })
            .ToArray();
        var cart = new CommerceCartSnapshot(tenantKey, userId, sanitized);
        await cartPersistence.SaveCartAsync(cart, cancellationToken);
        return cart;
    }

    public Task<CommerceProfileSnapshot> GetProfileAsync(
        string tenantKey,
        string userId,
        string fallbackEmail,
        CancellationToken cancellationToken = default) =>
        profilePersistence.GetProfileAsync(tenantKey, userId, fallbackEmail, cancellationToken);

    public async Task<CommerceProfileSnapshot> UpdateProfileAsync(
        string tenantKey,
        string userId,
        string fallbackEmail,
        string displayName,
        string phone,
        string companyName,
        CancellationToken cancellationToken = default,
        string? taxCode = null,
        string? companyAddress = null)
    {
        var existing = await profilePersistence.GetProfileAsync(tenantKey, userId, fallbackEmail, cancellationToken);
        // The price tier is kept as stored: only SetPriceTierAsync (operator) may change it.
        var profile = existing with
        {
            DisplayName = displayName.Trim(),
            Phone = phone.Trim(),
            CompanyName = companyName.Trim(),
            // Null leaves the stored value: older clients do not send these fields.
            TaxCode = taxCode is null ? existing.TaxCode : taxCode.Trim(),
            CompanyAddress = companyAddress is null ? existing.CompanyAddress : companyAddress.Trim(),
            // An operator may have created the row (price tier) before the buyer had an email on it.
            Email = string.IsNullOrWhiteSpace(existing.Email) ? fallbackEmail : existing.Email,
        };
        await profilePersistence.SaveProfileAsync(profile, cancellationToken);
        return profile;
    }

    public async Task<CommerceProfileSnapshot?> SetPriceTierAsync(
        string tenantKey,
        string userId,
        string priceTier,
        CancellationToken cancellationToken = default)
    {
        var tier = TryNormalizePriceTier(priceTier);
        if (tier is null)
            return null;
        var existing = await profilePersistence.GetProfileAsync(tenantKey, userId, "", cancellationToken);
        var profile = existing with { PriceTier = tier };
        await profilePersistence.SaveProfileAsync(profile, cancellationToken);
        return profile;
    }

    public Task<IReadOnlyList<CommerceNotificationSnapshot>> GetNotificationsAsync(
        string tenantKey,
        string userId,
        CancellationToken cancellationToken = default) =>
        notificationPersistence.GetNotificationsAsync(tenantKey, userId, cancellationToken);

    public Task MarkNotificationAsReadAsync(
        Guid notificationId,
        string tenantKey,
        string userId,
        CancellationToken cancellationToken = default) =>
        notificationPersistence.MarkAsReadAsync(notificationId, tenantKey, userId, cancellationToken);

    /// <summary>
    /// Vietnamese tax identifier: an enterprise MST (10 digits, or 10 digits and a 3-digit branch
    /// suffix such as 0123456789-001), or a 12-digit citizen ID (CCCD), which business households
    /// and individuals use as their tax code (MISA lists it as "MST/CCCD chủ hộ"). Empty means
    /// "not given".
    /// </summary>
    public static bool IsValidTaxCode(string? taxCode) =>
        string.IsNullOrWhiteSpace(taxCode) ||
        System.Text.RegularExpressions.Regex.IsMatch(taxCode.Trim(), @"^(\d{10}(-\d{3})?|\d{12})$");

    public static string? TryNormalizePriceTier(string? tier) => tier?.Trim().ToLowerInvariant() switch
    {
        "standard" => "standard",
        "wholesale" => "wholesale",
        "distributor" => "distributor",
        _ => null,
    };
}
