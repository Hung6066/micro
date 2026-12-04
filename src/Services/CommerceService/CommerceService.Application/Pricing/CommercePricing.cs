namespace His.Hope.CommerceService.Application.Pricing;

/// <summary>
/// Currency and VAT rules for commerce orders. Bound from <c>Commerce:Pricing</c>.
/// </summary>
/// <param name="Currency">ISO 4217 code every catalog price is in.</param>
/// <param name="VatRate">
/// VAT rate applied to orders (0.08 = 8 %). Vietnam's standard rate is 10 %; the reduced 8 % rate
/// applies to many goods while the National Assembly's VAT reduction is in force. Accounting must
/// confirm the rate for the catalog and set it in configuration.
/// </param>
/// <param name="PricesIncludeVat">
/// True: catalog prices already include VAT, so the order total is what the buyer pays and the
/// VAT amount is the part of it that is tax. False: VAT is added on top of the catalog prices.
/// </param>
public sealed record CommercePricingPolicy(
    string Currency = "VND",
    decimal VatRate = 0.08m,
    bool PricesIncludeVat = true)
{
    public static CommercePricingPolicy Default { get; } = new();

    public CommercePricingPolicy Normalize()
    {
        var currency = string.IsNullOrWhiteSpace(Currency) ? "VND" : Currency.Trim().ToUpperInvariant();
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            throw new InvalidOperationException("Commerce:Pricing:Currency must be an ISO 4217 code.");
        if (VatRate is < 0 or > 1)
            throw new InvalidOperationException("Commerce:Pricing:VatRate must be between 0 and 1.");
        return this with { Currency = currency };
    }
}

/// <summary>Order amounts after VAT: <c>Total = Net + Vat</c>, each rounded to the currency's minor unit.</summary>
public readonly record struct CommerceOrderAmounts(decimal Net, decimal Vat, decimal Total);

public static class CommercePricing
{
    /// <summary>Distributor discount off the wholesale price.</summary>
    public const decimal DistributorFactor = 0.92m;

    /// <summary>Decimal places of the currency's minor unit (VND has none).</summary>
    public static int MinorUnits(string currency) => currency.Trim().ToUpperInvariant() switch
    {
        "VND" or "JPY" or "KRW" or "CLP" or "ISK" => 0,
        "BHD" or "KWD" or "OMR" or "JOD" or "TND" => 3,
        _ => 2,
    };

    public static decimal Round(decimal amount, string currency) =>
        Math.Round(amount, MinorUnits(currency), MidpointRounding.AwayFromZero);

    /// <summary>The unit price a buyer of <paramref name="priceTier"/> pays, rounded to the currency.</summary>
    public static decimal ResolveUnitPrice(decimal retailUnitPrice, decimal wholesaleUnitPrice, string? priceTier, string currency) =>
        Round(
            priceTier?.Trim().ToLowerInvariant() switch
            {
                "distributor" => wholesaleUnitPrice * DistributorFactor,
                "wholesale" => wholesaleUnitPrice,
                _ => retailUnitPrice,
            },
            currency);

    /// <summary>Splits (or adds) VAT on the sum of the order lines.</summary>
    public static CommerceOrderAmounts Amounts(decimal linesTotal, CommercePricingPolicy policy)
    {
        var lines = Round(linesTotal, policy.Currency);
        if (policy.VatRate == 0)
            return new(lines, 0, lines);

        if (policy.PricesIncludeVat)
        {
            var vat = Round(lines * policy.VatRate / (1 + policy.VatRate), policy.Currency);
            return new(lines - vat, vat, lines);
        }

        var added = Round(lines * policy.VatRate, policy.Currency);
        return new(lines, added, lines + added);
    }
}
