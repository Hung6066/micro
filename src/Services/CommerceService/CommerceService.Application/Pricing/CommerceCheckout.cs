namespace His.Hope.CommerceService.Application.Pricing;

/// <summary>
/// Shipping fee rule shown before the buyer confirms (Bộ Công Thương: fees and the total must be visible before the
/// order is placed). Bound from <c>Commerce:Shipping</c>. Provinces of the Mekong Delta region pay <see cref="LocalFee"/>,
/// all others <see cref="OtherFee"/>; a goods total of at least <see cref="FreeFrom"/> ships free (0 = never free).
/// Amounts are VND and include VAT, like catalog prices.
/// </summary>
public sealed class CommerceShippingOptions
{
    public const string SectionName = "Commerce:Shipping";

    public decimal LocalFee { get; set; } = 30_000m;
    public decimal OtherFee { get; set; } = 50_000m;
    public decimal FreeFrom { get; set; } = 1_000_000m;

    /// <summary>Region of the local fee: the Mekong Delta provinces after the 2025 merger.</summary>
    public string[] LocalProvinces { get; set; } = ["Cần Thơ", "An Giang", "Cà Mau", "Đồng Tháp", "Tây Ninh", "Vĩnh Long"];
}

public static class CommerceProvinces
{
    /// <summary>The 34 province-level units in effect from 1 July 2025.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        "An Giang", "Bắc Ninh", "Cà Mau", "Cao Bằng", "Cần Thơ", "Đà Nẵng", "Đắk Lắk", "Điện Biên", "Đồng Nai", "Đồng Tháp",
        "Gia Lai", "Hà Nội", "Hà Tĩnh", "Hải Phòng", "Hưng Yên", "Huế", "Khánh Hòa", "Lai Châu", "Lâm Đồng", "Lạng Sơn",
        "Lào Cai", "Nghệ An", "Ninh Bình", "Phú Thọ", "Quảng Ngãi", "Quảng Ninh", "Quảng Trị", "Sơn La", "Tây Ninh",
        "Thái Nguyên", "Thanh Hóa", "TP. Hồ Chí Minh", "Tuyên Quang", "Vĩnh Long",
    ];

    /// <summary>
    /// The canonical name for user input ("tp hcm", "Hồ Chí Minh", "dong thap"), or null when it is not one of the 34
    /// current units. Names from before the 2025 merger are not accepted: addresses use the new two-level format.
    /// </summary>
    public static string? Normalize(string? value)
    {
        var key = Fold(value);
        if (key.Length == 0) return null;
        if (key is "ho chi minh" or "tp ho chi minh" or "thanh pho ho chi minh" or "hcm" or "tp hcm" or "tphcm" or "sai gon")
            return "TP. Hồ Chí Minh";
        key = key.StartsWith("tinh ", StringComparison.Ordinal) ? key[5..] : key.StartsWith("thanh pho ", StringComparison.Ordinal) ? key[10..] : key;
        return All.FirstOrDefault(province => Fold(province) == key);
    }

    /// <summary>Lower case, no accents, single spaces: how province names are compared.</summary>
    public static string Fold(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant().Replace('đ', 'd').Replace("tp.", "tp ", StringComparison.Ordinal);
        var decomposed = text.Normalize(System.Text.NormalizationForm.FormD);
        var chars = decomposed.Where(ch => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark);
        return string.Join(' ', new string(chars.ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

public static class CommercePaymentMethods
{
    public const string BankTransfer = "bank_transfer";
    public const string CashOnDelivery = "cod";
    /// <summary>Deferred payment on the buyer company's terms (net15/30/60); only for companies Nacoms gave terms.</summary>
    public const string CompanyCredit = "company_credit";

    public static IReadOnlyList<string> AllowedFor(string? companyPaymentTerms) =>
        companyPaymentTerms is { Length: > 0 } terms && terms != "prepaid"
            ? [BankTransfer, CashOnDelivery, CompanyCredit]
            : [BankTransfer, CashOnDelivery];
}

/// <summary>What the buyer sees before confirming: goods (with VAT), shipping and the amount to pay.</summary>
public sealed record CommerceCheckoutQuote(
    decimal GoodsTotal,
    decimal VatAmount,
    decimal ShippingFee,
    decimal Total,
    string Currency,
    string Province,
    decimal? FreeShippingFrom,
    decimal? RemainingForFreeShipping,
    IReadOnlyList<string> PaymentMethods);

public static class CommerceShipping
{
    public static decimal FeeFor(string province, decimal goodsTotal, CommerceShippingOptions options, string currency = "VND")
    {
        if (options.FreeFrom > 0 && goodsTotal >= options.FreeFrom) return 0m;
        var local = options.LocalProvinces.Any(p => CommerceProvinces.Fold(p) == CommerceProvinces.Fold(province));
        return CommercePricing.Round(Math.Max(0, local ? options.LocalFee : options.OtherFee), currency);
    }

    public static CommerceCheckoutQuote Quote(string province, decimal goodsTotal, decimal vatAmount, string currency,
        CommerceShippingOptions options, string? companyPaymentTerms)
    {
        var fee = FeeFor(province, goodsTotal, options, currency);
        decimal? freeFrom = options.FreeFrom > 0 ? options.FreeFrom : null;
        decimal? remaining = freeFrom is { } threshold && fee > 0 ? threshold - goodsTotal : null;
        return new CommerceCheckoutQuote(goodsTotal, vatAmount, fee, goodsTotal + fee, currency, province, freeFrom, remaining,
            CommercePaymentMethods.AllowedFor(companyPaymentTerms));
    }
}
