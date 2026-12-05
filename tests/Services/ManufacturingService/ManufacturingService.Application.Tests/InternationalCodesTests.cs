using His.Hope.ManufacturingService.Domain;

namespace ManufacturingService.Application.Tests;

public sealed class Gs1IdentifiersTests
{
    private const string Prefix = "8938550224";

    [Theory]
    [InlineData("893855022442", 8)] // the company's GTIN-13 example: 8938550224 42 8
    [InlineData("893855022400", 8)] // the company GLN 8938550224008
    [InlineData("400638133393", 1)] // GS1 example GTIN-13 4006381333931
    [InlineData("0001234560001", 2)]
    [InlineData("9638507", 4)]      // GTIN-8 96385074
    public void Computes_the_mod_10_check_digit(string body, int expected) =>
        Assert.Equal(expected, Gs1Identifiers.ComputeCheckDigit(body));

    [Theory]
    [InlineData("96385074", true)]           // GTIN-8
    [InlineData("036000291452", true)]       // GTIN-12 (UPC-A)
    [InlineData("8938550224428", true)]      // GTIN-13
    [InlineData("4006381333931", true)]
    [InlineData("18938550224425", true)]     // GTIN-14, indicator 1
    [InlineData("8938550224427", false)]     // wrong check digit
    [InlineData("893855022442", false)]      // 12 digits but wrong check
    [InlineData("89385502244281", false)]    // 14 digits, wrong check
    [InlineData("893855022442X", false)]
    [InlineData("1234567", false)]           // unsupported length
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Validates_gtins(string? gtin, bool valid) => Assert.Equal(valid, Gs1Identifiers.IsValidGtin(gtin));

    [Theory]
    [InlineData("8938550224008", true)]
    [InlineData("8938550224009", false)]
    [InlineData("893855022400", false)]
    public void Validates_glns(string gln, bool valid) => Assert.Equal(valid, Gs1Identifiers.IsValidGln(gln));

    [Theory]
    [InlineData("8938550224", true)]
    [InlineData("893855", true)]
    [InlineData("893855022401", true)]
    [InlineData("89385", false)]
    [InlineData("8938550224011", false)]
    [InlineData("89385A0224", false)]
    public void Validates_company_prefixes(string prefix, bool valid) => Assert.Equal(valid, Gs1Identifiers.IsValidCompanyPrefix(prefix));

    [Theory]
    [InlineData("8938550224428", true)]
    [InlineData("18938550224425", true)]   // GTIN-14 of the same item: prefix after the indicator
    [InlineData("4006381333931", false)]
    [InlineData("96385074", false)]        // GTIN-8 has no company prefix
    public void Checks_the_gtin_company_prefix(string gtin, bool expected) =>
        Assert.Equal(expected, Gs1Identifiers.GtinHasCompanyPrefix(gtin, Prefix));

    [Fact]
    public void Checks_the_gln_company_prefix()
    {
        Assert.True(Gs1Identifiers.GlnHasCompanyPrefix("8938550224008", Prefix));
        Assert.False(Gs1Identifiers.GlnHasCompanyPrefix("4006381333931", Prefix));
    }

    [Fact]
    public void Composes_a_gtin13_from_prefix_and_item_reference()
    {
        Assert.Equal("8938550224428", Gs1Identifiers.ComposeGtin13(Prefix, 42));
        Assert.Equal(100, Gs1Identifiers.ItemReferenceCapacity(Prefix));
        Assert.Throws<ArgumentOutOfRangeException>(() => Gs1Identifiers.ComposeGtin13(Prefix, 100));
    }

    [Fact]
    public void Suggests_the_lowest_free_item_reference()
    {
        var used = new[] { Gs1Identifiers.ComposeGtin13(Prefix, 0), Gs1Identifiers.ComposeGtin13(Prefix, 1), Gs1Identifiers.ComposeGtin13(Prefix, 3), "4006381333931", null };

        var suggestion = Gs1Identifiers.SuggestNextGtin13(Prefix, used);

        Assert.NotNull(suggestion);
        Assert.Equal(Gs1Identifiers.ComposeGtin13(Prefix, 2), suggestion!.Gtin);
        Assert.Equal("02", suggestion.ItemReference);
        Assert.Equal(3, suggestion.UsedCount);
        Assert.Equal(100, suggestion.Capacity);
        Assert.True(Gs1Identifiers.IsValidGtin(suggestion.Gtin));
    }

    [Fact]
    public void Returns_no_suggestion_when_every_item_reference_is_used()
    {
        var used = Enumerable.Range(0, 100).Select(i => Gs1Identifiers.ComposeGtin13(Prefix, i));
        Assert.Null(Gs1Identifiers.SuggestNextGtin13(Prefix, used));
    }
}

public sealed class MasterDataCodePolicyTests
{
    private const string Prefix = "8938550224";

    [Fact]
    public void Issued_gtin_must_carry_the_tenant_prefix_when_configured()
    {
        Assert.Equal(CodeCheck.Ok("8938550224428"), MasterDataCodePolicy.IssuedGtin(" 893 8550-224428 ", Prefix));
        Assert.Equal(MasterDataCodePolicy.GtinPrefixMismatch, MasterDataCodePolicy.IssuedGtin("4006381333931", Prefix).Error);
        Assert.Null(MasterDataCodePolicy.IssuedGtin("4006381333931", null).Error);
        Assert.Equal(MasterDataCodePolicy.InvalidGtin, MasterDataCodePolicy.IssuedGtin("8938550224427", Prefix).Error);
        Assert.Equal(CodeCheck.Empty, MasterDataCodePolicy.IssuedGtin("  ", Prefix));
    }

    [Fact]
    public void Partner_codes_accept_any_prefix()
    {
        Assert.Null(MasterDataCodePolicy.PartnerGtin("4006381333931").Error);
        Assert.Null(MasterDataCodePolicy.PartnerGln("4006381333931").Error);
        Assert.Equal(MasterDataCodePolicy.InvalidGln, MasterDataCodePolicy.PartnerGln("4006381333932").Error);
    }

    [Fact]
    public void Issued_gln_must_carry_the_tenant_prefix()
    {
        Assert.Null(MasterDataCodePolicy.IssuedGln("8938550224008", Prefix).Error);
        Assert.Equal(MasterDataCodePolicy.GlnPrefixMismatch, MasterDataCodePolicy.IssuedGln("4006381333931", Prefix).Error);
    }

    [Theory]
    [InlineData("0804.50.20", "0804.50.20")]
    [InlineData("08045020", "0804.50.20")]
    [InlineData(" 0813 40 90 ", "0813.40.90")]
    public void Normalizes_hs_codes(string input, string expected) => Assert.Equal(expected, MasterDataCodePolicy.HsCode(input).Value);

    [Theory]
    [InlineData("0804.50")]
    [InlineData("080450201")]
    [InlineData("0804-50-20")]
    [InlineData("08A45020")]
    public void Rejects_bad_hs_codes(string input) => Assert.Equal(MasterDataCodePolicy.InvalidHsCode, MasterDataCodePolicy.HsCode(input).Error);

    [Theory]
    [InlineData("0312345678", "VN", true)]
    [InlineData("0312345678-001", "VN", true)]
    [InlineData("031234567", "VN", false)]
    [InlineData("0312345678-01", "VN", false)]
    [InlineData("DE123456789", "VN", false)]
    [InlineData("DE123456789", "DE", true)]   // foreign tax numbers are kept as typed
    [InlineData("anything", null, true)]      // no country: not checked as an MST
    public void Validates_supplier_tax_codes(string taxCode, string? country, bool valid) =>
        Assert.Equal(valid, MasterDataCodePolicy.SupplierTaxCode(taxCode, country).Error is null);

    [Fact]
    public void Validates_reference_codes()
    {
        Assert.Equal("KGM", MasterDataCodePolicy.UneceUnit("kgm").Value);
        Assert.Equal(MasterDataCodePolicy.InvalidUneceCode, MasterDataCodePolicy.UneceUnit("XYZ").Error);
        Assert.Equal("VN", MasterDataCodePolicy.Country("vn").Value);
        Assert.Equal(MasterDataCodePolicy.InvalidCountryCode, MasterDataCodePolicy.Country("XX").Error);
        Assert.Equal("VND", MasterDataCodePolicy.Currency(" vnd ").Value);
        Assert.Equal(MasterDataCodePolicy.InvalidCurrency, MasterDataCodePolicy.Currency("VNX").Error);
        Assert.Equal(MasterDataCodePolicy.InvalidCurrency, MasterDataCodePolicy.Currency("").Error);
        Assert.Equal(MasterDataCodePolicy.InvalidCompanyPrefix, MasterDataCodePolicy.CompanyPrefix("12345").Error);
        Assert.True(MasterDataCodePolicy.IsValidationError(MasterDataCodePolicy.InvalidGtin));
        Assert.False(MasterDataCodePolicy.IsValidationError(MasterDataCodePolicy.ProductGtinExists));
    }

    [Fact]
    public void Supplier_country_must_be_iso_3166()
    {
        Assert.Null(SupplierGovernancePolicy.ValidateProfile("Draft", "Standard", "VN", null));
        Assert.Equal("invalid_supplier_country_code", SupplierGovernancePolicy.ValidateProfile("Draft", "Standard", "XX", null));
    }
}

public sealed class ReferenceCodesTests
{
    [Fact]
    public void Lists_are_complete_and_unique()
    {
        Assert.Equal(249, ReferenceCodes.Countries.Count);
        Assert.Equal(ReferenceCodes.Countries.Count, ReferenceCodes.Countries.Select(x => x.Code).Distinct().Count());
        Assert.Equal(ReferenceCodes.Currencies.Count, ReferenceCodes.Currencies.Select(x => x.Code).Distinct().Count());
        Assert.Equal(ReferenceCodes.UneceUnits.Count, ReferenceCodes.UneceUnits.Select(x => x.Code).Distinct().Count());
        Assert.All(ReferenceCodes.Countries, x => Assert.Matches("^[A-Z]{2}$", x.Code));
        Assert.All(ReferenceCodes.Currencies, x => Assert.Matches("^[A-Z]{3}$", x.Code));
    }

    [Fact]
    public void Every_internal_uom_mapping_points_at_a_listed_unece_code()
    {
        Assert.All(ReferenceCodes.InternalUomToUnece.Values, code => Assert.True(ReferenceCodes.IsUneceUnit(code), code));
        Assert.Equal("KGM", ReferenceCodes.UneceCodeForInternalUom("KG"));
        Assert.Equal("LTR", ReferenceCodes.UneceCodeForInternalUom("L"));
        Assert.Null(ReferenceCodes.UneceCodeForInternalUom("unknown"));
    }
}

public sealed class DocumentNumberingTests
{
    [Fact]
    public void Formats_prefix_period_and_four_digit_sequence()
    {
        Assert.Equal("PO-2612-0001", DocumentNumbering.Format("PO", "2612", 1));
        Assert.Equal("MO-2612-12345", DocumentNumbering.Format("MO", "2612", 12345));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentNumbering.Format("PO", "2612", 0));
    }

    [Fact]
    public void The_period_follows_vietnam_time()
    {
        Assert.Equal("2701", DocumentNumbering.Period(new DateTimeOffset(2026, 12, 31, 17, 30, 0, TimeSpan.Zero)));
        Assert.Equal("2612", DocumentNumbering.Period(new DateTimeOffset(2026, 12, 31, 16, 59, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Knows_the_six_document_types()
    {
        Assert.Equal(["PO", "MO", "BATCH", "CAPA", "DEV", "RFQ"], DocumentNumbering.Types.Select(x => x.Prefix));
        Assert.Equal("CAPA", DocumentNumbering.Find("CAPA")!.Prefix);
        Assert.Null(DocumentNumbering.Find("invoice"));
    }
}
