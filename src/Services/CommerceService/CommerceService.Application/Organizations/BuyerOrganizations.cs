using System.Globalization;
using System.Text;
using His.Hope.CommerceService.Application.Customer;

namespace His.Hope.CommerceService.Application.Organizations;

/// <summary>
/// A buyer company: the commercial unit Nacoms sells to (legal entity, tax code, price tier,
/// payment terms, credit). People are its members. Design: docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md.
/// </summary>
public sealed record BuyerOrganizationSnapshot(
    Guid Id,
    string TenantKey,
    string Code,
    string LegalName,
    string TaxCode,
    string Status,
    string PriceTier,
    string PaymentTerms,
    decimal? CreditLimit,
    string Currency,
    decimal? ApprovalThreshold,
    decimal? SecondApprovalThreshold,
    string ErpCustomerCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int MemberCount = 0);

public sealed record BuyerAddressSnapshot(
    Guid Id,
    string TenantKey,
    Guid OrganizationId,
    string Kind,
    string Label,
    string Recipient,
    string Phone,
    string Line,
    string Ward,
    string Province,
    bool IsDefault,
    bool Active);

public sealed record BuyerMemberSnapshot(
    string TenantKey,
    Guid OrganizationId,
    string UserId,
    string Role,
    decimal? SpendingLimit,
    string Status,
    DateTimeOffset JoinedAt,
    string DisplayName = "",
    string Email = "");

public static class BuyerOrganizationStatuses
{
    public const string Pending = "pending";
    public const string Active = "active";
    public const string Suspended = "suspended";
    public const string Closed = "closed";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Pending, Active, Suspended, Closed };

    /// <summary>Closed is final; everything else can move between pending, active and suspended.</summary>
    public static bool CanTransition(string current, string requested) =>
        All.Contains(requested) && (current == requested || current != Closed);
}

public static class BuyerMemberRoles
{
    public const string Admin = "admin";
    public const string Approver = "approver";
    public const string Purchaser = "purchaser";
    public const string Viewer = "viewer";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Admin, Approver, Purchaser, Viewer };
}

public static class BuyerMemberStatuses
{
    public const string Invited = "invited";
    public const string Active = "active";
    public const string Removed = "removed";
}

public static class BuyerPaymentTerms
{
    public const string Prepaid = "prepaid";
    public const string Cod = "cod";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Prepaid, Cod, "net15", "net30", "net60" };

    /// <summary>Terms where the buyer pays after delivery, so the company carries a balance.</summary>
    public static bool IsDeferred(string terms) => terms.StartsWith("net", StringComparison.Ordinal);

    /// <summary>Days until an invoice is due (0 for prepaid / COD).</summary>
    public static int DueDays(string terms) =>
        IsDeferred(terms) && int.TryParse(terms.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var days) ? days : 0;
}

public static class BuyerAddressKinds
{
    public const string Billing = "billing";
    public const string Shipping = "shipping";
}

/// <summary>Input of an operator create/update; validated by <see cref="BuyerOrganizationRules.Validate"/>.</summary>
public sealed record BuyerOrganizationInput(
    string Code,
    string LegalName,
    string? TaxCode,
    string PriceTier,
    string PaymentTerms,
    decimal? CreditLimit,
    decimal? ApprovalThreshold,
    decimal? SecondApprovalThreshold,
    string? ErpCustomerCode);

public static class BuyerOrganizationRules
{
    /// <summary>Field errors (camelCase keys), empty when the input is valid.</summary>
    public static Dictionary<string, string[]> Validate(BuyerOrganizationInput input)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(input.Code) || input.Code.Trim().Length > 30)
            errors["code"] = ["Code is required (at most 30 characters)."];
        if (string.IsNullOrWhiteSpace(input.LegalName) || input.LegalName.Trim().Length > 300)
            errors["legalName"] = ["Legal name is required (at most 300 characters)."];
        if (!CommerceCustomerWorkflow.IsValidTaxCode(input.TaxCode))
            errors["taxCode"] = ["Tax code must be a 10-digit MST (optionally -NNN) or a 12-digit CCCD."];
        if (CommerceCustomerWorkflow.TryNormalizePriceTier(input.PriceTier) is null)
            errors["priceTier"] = ["Price tier must be standard, wholesale or distributor."];
        if (!BuyerPaymentTerms.All.Contains(input.PaymentTerms))
            errors["paymentTerms"] = ["Payment terms must be prepaid, cod, net15, net30 or net60."];
        else if (BuyerPaymentTerms.IsDeferred(input.PaymentTerms) && input.CreditLimit is not > 0)
            errors["creditLimit"] = ["Deferred payment terms need a credit limit above zero."];
        if (input.CreditLimit is < 0)
            errors["creditLimit"] = ["Credit limit cannot be negative."];
        if (input.ApprovalThreshold is < 0 || input.SecondApprovalThreshold is < 0)
            errors["approvalThreshold"] = ["Approval thresholds cannot be negative."];
        if (input.ApprovalThreshold is { } first && input.SecondApprovalThreshold is { } second && second <= first)
            errors["secondApprovalThreshold"] = ["The second approval threshold must be above the first."];
        if (input.ErpCustomerCode is { Length: > 50 })
            errors["erpCustomerCode"] = ["ERP customer code is limited to 50 characters."];
        return errors;
    }

    /// <summary>Tax code as stored and compared: trimmed, no inner spaces.</summary>
    public static string NormalizeTaxCode(string? taxCode) =>
        string.IsNullOrWhiteSpace(taxCode) ? "" : new string(taxCode.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static readonly string[] LegalFormWords =
    [
        "cong ty", "cty", "tnhh", "co phan", "cp", "mtv", "mot thanh vien", "trach nhiem huu han",
        "doanh nghiep tu nhan", "dntn", "ho kinh doanh", "hkd", "jsc", "co ltd", "ltd", "company",
    ];

    /// <summary>
    /// Company name reduced for matching profiles without a tax code: lower case, no Vietnamese
    /// diacritics, legal-form words ("Công ty TNHH", "CP", ...) and punctuation removed.
    /// </summary>
    public static string NormalizeCompanyName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";
        var decomposed = name.Trim().ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            builder.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        var text = " " + string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)) + " ";
        foreach (var word in LegalFormWords.OrderByDescending(word => word.Length))
            text = text.Replace(" " + word + " ", " ", StringComparison.Ordinal);
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>Storage of buyer companies, their addresses and members (tenant-scoped).</summary>
public interface ICommerceOrganizationPersistence
{
    Task<IReadOnlyList<BuyerOrganizationSnapshot>> ListAsync(string tenantKey, string? search, string? status, int skip, int take, CancellationToken cancellationToken = default);

    Task<BuyerOrganizationSnapshot?> GetAsync(Guid id, string tenantKey, CancellationToken cancellationToken = default);

    /// <summary>Returns null when the code or tax code is already used in the tenant.</summary>
    Task<BuyerOrganizationSnapshot?> CreateAsync(BuyerOrganizationSnapshot organization, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves commercial fields if the row is still at <paramref name="expectedUpdatedAt"/>
    /// (optimistic concurrency). Result: the saved row, or a conflict reason.
    /// </summary>
    Task<(BuyerOrganizationSnapshot? Organization, string? Error)> UpdateAsync(
        Guid id, string tenantKey, BuyerOrganizationInput input, DateTimeOffset expectedUpdatedAt, CancellationToken cancellationToken = default);

    Task<(BuyerOrganizationSnapshot? Organization, string? Error)> SetStatusAsync(Guid id, string tenantKey, string status, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BuyerMemberSnapshot>> ListMembersAsync(Guid organizationId, string tenantKey, CancellationToken cancellationToken = default);

    /// <summary>Adds or updates a member; null when the organization does not exist.</summary>
    Task<BuyerMemberSnapshot?> UpsertMemberAsync(Guid organizationId, string tenantKey, string userId, string role, decimal? spendingLimit, CancellationToken cancellationToken = default);

    /// <summary>Marks a member removed. Refuses to remove the last active admin ("last_admin").</summary>
    Task<string?> RemoveMemberAsync(Guid organizationId, string tenantKey, string userId, CancellationToken cancellationToken = default);

    /// <summary>Active memberships of a person, across all companies of the tenant.</summary>
    Task<IReadOnlyList<BuyerMemberSnapshot>> ListMembershipsOfUserAsync(string tenantKey, string userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BuyerAddressSnapshot>> ListAddressesAsync(Guid organizationId, string tenantKey, bool includeInactive, CancellationToken cancellationToken = default);

    /// <summary>Adds (Id = Guid.Empty) or updates an address; a new default clears the previous default of the same kind.</summary>
    Task<BuyerAddressSnapshot?> UpsertAddressAsync(BuyerAddressSnapshot address, CancellationToken cancellationToken = default);
}
