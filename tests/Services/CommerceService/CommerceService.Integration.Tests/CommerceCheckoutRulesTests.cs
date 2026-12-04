using FluentAssertions;
using His.Hope.CommerceService.Application.Pricing;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceCheckoutRulesTests
{
    private static readonly CommerceShippingOptions Options = new() { LocalFee = 30_000m, OtherFee = 50_000m, FreeFrom = 1_000_000m };

    [Theory]
    [InlineData("Đồng Tháp", "Đồng Tháp")]
    [InlineData("tinh dong thap", "Đồng Tháp")]
    [InlineData("TP HCM", "TP. Hồ Chí Minh")]
    [InlineData("Thành phố Hồ Chí Minh", "TP. Hồ Chí Minh")]
    [InlineData("Huế", "Huế")]
    public void The_34_current_provinces_are_recognised(string input, string expected) =>
        CommerceProvinces.Normalize(input).Should().Be(expected);

    [Fact]
    public void Unknown_places_are_not_provinces()
    {
        CommerceProvinces.Normalize("Atlantis").Should().BeNull();
        // Pre-2025 provinces are not accepted: addresses use the new administrative units only.
        CommerceProvinces.Normalize("Bình Dương").Should().BeNull();
        CommerceProvinces.Normalize("Tiền Giang").Should().BeNull();
        CommerceProvinces.Normalize("").Should().BeNull();
        CommerceProvinces.All.Should().HaveCount(34);
    }

    [Fact]
    public void Mekong_delta_pays_the_local_fee_others_the_other_fee_and_big_orders_ship_free()
    {
        CommerceShipping.FeeFor("Cần Thơ", 200_000m, Options).Should().Be(30_000m);
        CommerceShipping.FeeFor("Hà Nội", 200_000m, Options).Should().Be(50_000m);
        CommerceShipping.FeeFor("Hà Nội", 1_000_000m, Options).Should().Be(0m);
    }

    [Fact]
    public void The_quote_shows_what_is_left_for_free_shipping_and_the_payment_methods()
    {
        var quote = CommerceShipping.Quote("Hà Nội", 800_000m, 59_259m, "VND", Options, companyPaymentTerms: null);
        quote.Total.Should().Be(850_000m);
        quote.RemainingForFreeShipping.Should().Be(200_000m);
        quote.PaymentMethods.Should().Equal(CommercePaymentMethods.BankTransfer, CommercePaymentMethods.CashOnDelivery);
        CommerceShipping.Quote("Hà Nội", 800_000m, 0m, "VND", Options, "net30").PaymentMethods.Should().Contain(CommercePaymentMethods.CompanyCredit);
    }
}
