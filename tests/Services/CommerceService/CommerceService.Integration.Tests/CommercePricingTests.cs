using FluentAssertions;
using His.Hope.CommerceService.Application.Orders;
using His.Hope.CommerceService.Application.Pricing;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommercePricingTests
{
    [Theory]
    [InlineData("standard", 125_000, 100_000, 125_000)]
    [InlineData("wholesale", 125_000, 100_001, 100_001)]
    // 100,001 x 0.92 = 92,000.92: VND has no minor unit, so the buyer pays 92,001.
    [InlineData("distributor", 125_000, 100_001, 92_001)]
    public void Unit_prices_are_rounded_to_the_currency(string tier, decimal retail, decimal wholesale, decimal expected)
    {
        CommercePricing.ResolveUnitPrice(retail, wholesale, tier, "VND").Should().Be(expected);
    }

    [Fact]
    public void Usd_keeps_two_decimals()
    {
        CommercePricing.ResolveUnitPrice(10m, 10.005m, "wholesale", "USD").Should().Be(10.01m);
    }

    [Fact]
    public void Vat_inclusive_prices_split_out_the_tax_without_changing_the_total()
    {
        var amounts = CommercePricing.Amounts(1_080_000m, new CommercePricingPolicy("VND", 0.08m, PricesIncludeVat: true));

        amounts.Should().Be(new CommerceOrderAmounts(1_000_000m, 80_000m, 1_080_000m));
    }

    [Fact]
    public void Vat_exclusive_prices_add_the_tax()
    {
        var amounts = CommercePricing.Amounts(1_000_000m, new CommercePricingPolicy("VND", 0.1m, PricesIncludeVat: false));

        amounts.Should().Be(new CommerceOrderAmounts(1_000_000m, 100_000m, 1_100_000m));
    }

    [Theory]
    [InlineData("vn")]
    [InlineData("VNDX")]
    public void Invalid_currency_is_refused(string currency)
    {
        var act = () => new CommercePricingPolicy(currency).Normalize();
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Orders_record_currency_vat_rate_and_vat_amount()
    {
        var productId = Guid.NewGuid();
        var order = CommerceOrderAggregate.Create(
            "tenant-a",
            "buyer-a",
            new CommerceCartSnapshot("tenant-a", "buyer-a", [new CommerceCartLineSnapshot(productId, 3)]),
            new CommerceProfileSnapshot("tenant-a", "buyer-a", "B", "b@example.com", "", "", "distributor"),
            [new CommerceProductSnapshot(productId, "tenant-a", "SKU", "Mango", "", 120_000m, 100_001m, 1, false, false)],
            pricing: new CommercePricingPolicy("VND", 0.08m))!.Snapshot;

        order.Lines.Single().UnitPrice.Should().Be(92_001m);
        order.TotalAmount.Should().Be(276_003m);
        order.Currency.Should().Be("VND");
        order.VatRate.Should().Be(0.08m);
        order.VatAmount.Should().Be(20_445m); // 276,003 x 0.08 / 1.08 = 20,444.67
    }
}
