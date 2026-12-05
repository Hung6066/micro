namespace His.Hope.ManufacturingService.Domain;

/// <summary>The normalized value of an optional code, or the error code that rejects it. A blank input gives (null, null).</summary>
public readonly record struct CodeCheck(string? Value, string? Error)
{
    public static CodeCheck Empty => new(null, null);
    public static CodeCheck Ok(string value) => new(value, null);
    public static CodeCheck Fail(string error) => new(null, error);
}

/// <summary>
/// Write-time validation of the international codes on master data. Every code is optional: a blank
/// value is accepted and stored as null. Identifiers the tenant issues itself must carry the tenant's
/// GS1 company prefix when one is configured; partner identifiers (supplier GTIN/GLN) may carry any prefix.
/// </summary>
public static class MasterDataCodePolicy
{
    public const string InvalidGtin = "invalid_gtin";
    public const string GtinPrefixMismatch = "gtin_prefix_mismatch";
    public const string InvalidGln = "invalid_gln";
    public const string GlnPrefixMismatch = "gln_prefix_mismatch";
    public const string InvalidHsCode = "invalid_hs_code";
    public const string InvalidUneceCode = "invalid_unece_code";
    public const string InvalidTaxCode = "invalid_tax_code";
    public const string InvalidCountryCode = "invalid_country_code";
    public const string InvalidCurrency = "invalid_currency";
    public const string InvalidCompanyPrefix = "invalid_gs1_company_prefix";
    public const string ProductGtinExists = "product_gtin_exists";
    public const string CompanyPrefixNotConfigured = "gs1_prefix_not_configured";
    public const string ItemReferencesExhausted = "gs1_item_references_exhausted";

    private static readonly HashSet<string> ValidationErrors = new(StringComparer.Ordinal)
    {
        InvalidGtin, GtinPrefixMismatch, InvalidGln, GlnPrefixMismatch, InvalidHsCode, InvalidUneceCode,
        InvalidTaxCode, InvalidCountryCode, InvalidCurrency, InvalidCompanyPrefix,
    };

    /// <summary>True for the error codes of this policy that mean "bad input" (HTTP 400).</summary>
    public static bool IsValidationError(string? error) => error is not null && ValidationErrors.Contains(error);

    /// <summary>A GTIN the tenant allocates (products): valid, and under the company prefix when one is configured.</summary>
    public static CodeCheck IssuedGtin(string? value, string? companyPrefix)
    {
        var check = PartnerGtin(value);
        if (check.Value is null || string.IsNullOrEmpty(companyPrefix)) return check;
        return Gs1Identifiers.GtinHasCompanyPrefix(check.Value, companyPrefix) ? check : CodeCheck.Fail(GtinPrefixMismatch);
    }

    /// <summary>A GTIN from a partner (materials bought in): any prefix, valid check digit.</summary>
    public static CodeCheck PartnerGtin(string? value)
    {
        var normalized = Gs1Identifiers.Normalize(value);
        if (normalized is null) return CodeCheck.Empty;
        return Gs1Identifiers.IsValidGtin(normalized) ? CodeCheck.Ok(normalized) : CodeCheck.Fail(InvalidGtin);
    }

    /// <summary>A GLN the tenant allocates (its facilities and locations): valid, and under the company prefix when configured.</summary>
    public static CodeCheck IssuedGln(string? value, string? companyPrefix)
    {
        var check = PartnerGln(value);
        if (check.Value is null || string.IsNullOrEmpty(companyPrefix)) return check;
        return Gs1Identifiers.GlnHasCompanyPrefix(check.Value, companyPrefix) ? check : CodeCheck.Fail(GlnPrefixMismatch);
    }

    /// <summary>A GLN from a partner (supplier): any prefix, valid check digit.</summary>
    public static CodeCheck PartnerGln(string? value)
    {
        var normalized = Gs1Identifiers.Normalize(value);
        if (normalized is null) return CodeCheck.Empty;
        return Gs1Identifiers.IsValidGln(normalized) ? CodeCheck.Ok(normalized) : CodeCheck.Fail(InvalidGln);
    }

    /// <summary>An 8-digit Vietnam HS (AHTN) code, stored as <c>NNNN.NN.NN</c>.</summary>
    public static CodeCheck HsCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return CodeCheck.Empty;
        return TradeCodes.NormalizeHsCode(value) is { } normalized ? CodeCheck.Ok(normalized) : CodeCheck.Fail(InvalidHsCode);
    }

    /// <summary>A UN/ECE Recommendation 20 unit code from <see cref="ReferenceCodes.UneceUnits"/>, stored upper case.</summary>
    public static CodeCheck UneceUnit(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return CodeCheck.Empty;
        var normalized = value.Trim().ToUpperInvariant();
        return ReferenceCodes.IsUneceUnit(normalized) ? CodeCheck.Ok(normalized) : CodeCheck.Fail(InvalidUneceCode);
    }

    /// <summary>An ISO 3166-1 alpha-2 country code, stored upper case.</summary>
    public static CodeCheck Country(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return CodeCheck.Empty;
        var normalized = value.Trim().ToUpperInvariant();
        return ReferenceCodes.IsCountry(normalized) ? CodeCheck.Ok(normalized) : CodeCheck.Fail(InvalidCountryCode);
    }

    /// <summary>An ISO 4217 currency code, stored upper case. Required where a currency is required.</summary>
    public static CodeCheck Currency(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return CodeCheck.Fail(InvalidCurrency);
        var normalized = value.Trim().ToUpperInvariant();
        return ReferenceCodes.IsCurrency(normalized) ? CodeCheck.Ok(normalized) : CodeCheck.Fail(InvalidCurrency);
    }

    /// <summary>
    /// A supplier tax code. Vietnamese suppliers (country VN) need a Vietnam MST:
    /// 10 digits, or 10-3 for a branch. Foreign tax numbers are kept as typed (up to 100 characters).
    /// </summary>
    public static CodeCheck SupplierTaxCode(string? value, string? countryCode)
    {
        if (string.IsNullOrWhiteSpace(value)) return CodeCheck.Empty;
        var trimmed = value.Trim();
        var vietnamese = countryCode is not null && countryCode.Trim().Equals("VN", StringComparison.OrdinalIgnoreCase);
        if (!vietnamese) return trimmed.Length <= 100 ? CodeCheck.Ok(trimmed) : CodeCheck.Fail(InvalidTaxCode);
        return TradeCodes.NormalizeVietnamTaxCode(trimmed) is { } mst ? CodeCheck.Ok(mst) : CodeCheck.Fail(InvalidTaxCode);
    }

    /// <summary>The tenant's GS1 company prefix: 6 to 12 digits.</summary>
    public static CodeCheck CompanyPrefix(string? value)
    {
        var normalized = Gs1Identifiers.Normalize(value);
        if (normalized is null) return CodeCheck.Empty;
        return Gs1Identifiers.IsValidCompanyPrefix(normalized) ? CodeCheck.Ok(normalized) : CodeCheck.Fail(InvalidCompanyPrefix);
    }
}
