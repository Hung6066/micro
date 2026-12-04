using FluentAssertions;
using His.Hope.CommerceService.Application.Organizations;
using Xunit;

namespace CommerceService.Integration.Tests;

public sealed class CommerceBankStatementMatcherTests
{
    private static readonly BankMatchCompany Alpha = new(Guid.NewGuid(), "ALPHA01", "0101234567", "KH-ALPHA");
    private static readonly BankMatchCompany Beta = new(Guid.NewGuid(), "BETA", "0109999999", "");
    private static readonly BankMatchCompany BetaBranch = new(Guid.NewGuid(), "BETAHCM", "0109999999-001", "");
    private static readonly BankMatchOrder AlphaOrder = new(Guid.Parse("1a2b3c4d-0000-4000-8000-000000000001"), Alpha.Id);
    private static readonly BankMatchOrder BetaOrder = new(Guid.Parse("9f8e7d6c-0000-4000-8000-000000000002"), Beta.Id);

    private static BankMatch Match(string description, decimal amount = 1_000_000m) =>
        CommerceBankStatementMatcher.Match(new BankStatementLine("FT1", DateTimeOffset.UtcNow, amount, description),
            [Alpha, Beta, BetaBranch], [AlphaOrder, BetaOrder]);

    [Theory]
    [InlineData("CTY ALPHA TT DON BH-1a2b3c4d")]
    [InlineData("thanh toan bh 1A2B3C4D")]
    [InlineData("TT BH1A2B3C4D cam on")]
    public void An_order_code_names_the_company_and_the_order(string description)
    {
        var match = Match(description);
        match.Status.Should().Be(BankMatchStatuses.Matched);
        match.OrganizationId.Should().Be(Alpha.Id);
        match.OrderId.Should().Be(AlphaOrder.Id);
        match.Rule.Should().Be("order_code");
    }

    [Fact]
    public void Two_orders_of_different_companies_are_ambiguous() =>
        Match("TT 1A2B3C4D VA 9F8E7D6C").Status.Should().Be(BankMatchStatuses.Ambiguous);

    [Fact]
    public void A_tax_code_names_the_company() =>
        Match("MST 0101234567 thanh toan cong no").Should().Be(new BankMatch(BankMatchStatuses.Matched, Alpha.Id, null, "tax_code"));

    [Fact]
    public void A_branch_tax_code_beats_the_head_office()
    {
        Match("CN HCM 0109999999-001 TT").OrganizationId.Should().Be(BetaBranch.Id);
        // The head office code alone could be either the head office or its branch.
        Match("0109999999 TT").Status.Should().Be(BankMatchStatuses.Ambiguous);
    }

    [Fact]
    public void A_company_or_misa_code_matches_only_as_a_whole_word()
    {
        Match("THANH TOAN KH-ALPHA THANG 11").OrganizationId.Should().Be(Alpha.Id);
        Match("chuyen tien ALPHA01").OrganizationId.Should().Be(Alpha.Id);
        Match("BETAHCMX tra tien").Status.Should().Be(BankMatchStatuses.Unmatched);
    }

    [Fact]
    public void Debits_and_unknown_payers_are_not_matched()
    {
        Match("TT 1A2B3C4D", amount: -500m).Status.Should().Be(BankMatchStatuses.Skipped);
        Match("Nguyen Van A chuyen tien").Status.Should().Be(BankMatchStatuses.Unmatched);
        Match("").Status.Should().Be(BankMatchStatuses.Unmatched);
    }
}
