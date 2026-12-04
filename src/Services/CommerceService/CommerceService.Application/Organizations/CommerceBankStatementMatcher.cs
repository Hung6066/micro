using System.Text.RegularExpressions;

namespace His.Hope.CommerceService.Application.Organizations;

/// <summary>One credit line of a bank statement, as the operator's CSV gives it.</summary>
public sealed record BankStatementLine(string? BankReference, DateTimeOffset? Date, decimal Amount, string? Description);

/// <summary>A buyer company the statement can be matched to.</summary>
public sealed record BankMatchCompany(Guid Id, string Code, string TaxCode, string ErpCustomerCode);

/// <summary>A company order the statement can name by its 8-character code (the start of the order id).</summary>
public sealed record BankMatchOrder(Guid Id, Guid OrganizationId);

public static class BankMatchStatuses
{
    public const string Matched = "matched";
    public const string Unmatched = "unmatched";
    public const string Ambiguous = "ambiguous";
    /// <summary>Money going out, or zero: not a customer payment.</summary>
    public const string Skipped = "skipped";
}

public sealed record BankMatch(string Status, Guid? OrganizationId, Guid? OrderId, string Rule);

/// <summary>
/// Finds which buyer company a bank transfer is from, by what Vietnamese transfer descriptions usually carry:
/// the order code ("BH-1a2b3c4d" / "1A2B3C4D"), the company tax code (MST, 10 digits or 10-3), or the company / MISA
/// customer code. The first rule that names exactly one company wins; a rule naming two companies is ambiguous and
/// the line is left for the operator. Nothing here guesses by amount or name.
/// </summary>
public static partial class CommerceBankStatementMatcher
{
    [GeneratedRegex("(?<![0-9A-F])(?:BH)?([0-9A-F]{8})(?![0-9A-F])")]
    private static partial Regex OrderCode();

    [GeneratedRegex("(?<!\\d)(\\d{10})(?:-?(\\d{3}))?(?!\\d)")]
    private static partial Regex TaxCode();

    [GeneratedRegex("[^A-Z0-9]+")]
    private static partial Regex Separators();

    public static BankMatch Match(BankStatementLine line, IReadOnlyList<BankMatchCompany> companies, IReadOnlyList<BankMatchOrder> orders)
    {
        if (line.Amount <= 0) return new BankMatch(BankMatchStatuses.Skipped, null, null, "not_a_credit");
        var text = (line.Description ?? "").ToUpperInvariant();
        if (text.Length == 0) return new BankMatch(BankMatchStatuses.Unmatched, null, null, "no_description");

        // 1. Order code. Separators are dropped first: banks often turn "BH-1a2b3c4d" into "BH 1A2B3C4D" or "BH1A2B3C4D".
        var compact = Separators().Replace(text, " ");
        var joined = compact.Replace("BH ", "BH", StringComparison.Ordinal);
        var codes = OrderCode().Matches(joined).Select(m => m.Groups[1].Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (codes.Count > 0)
        {
            var named = orders.Where(order => codes.Contains(order.Id.ToString("N")[..8])).ToArray();
            var byCompany = named.Select(order => order.OrganizationId).Distinct().ToArray();
            if (byCompany.Length == 1)
                return new BankMatch(BankMatchStatuses.Matched, byCompany[0], named.Length == 1 ? named[0].Id : null, "order_code");
            if (byCompany.Length > 1)
                return new BankMatch(BankMatchStatuses.Ambiguous, null, null, "order_code");
        }

        // 2. Tax code, digits only ("0101234567-001" = "0101234567001"). A branch code (13 digits) is the most
        //    specific; a 10-digit code names the company with that code, or its branch if only the branch is a buyer.
        var found = TaxCode().Matches(text.Replace("-", "", StringComparison.Ordinal))
            .Select(m => (Head: m.Groups[1].Value, Full: m.Groups[1].Value + m.Groups[2].Value)).ToArray();
        var branchCodes = found.Where(f => f.Full.Length == 13).Select(f => f.Full).ToHashSet(StringComparer.Ordinal);
        var headCodes = found.Select(f => f.Head).ToHashSet(StringComparer.Ordinal);
        if (Single(companies.Where(c => Digits(c.TaxCode) is { Length: 13 } tax && branchCodes.Contains(tax))) is ({ } branchStatus, var branchCompany))
            return new BankMatch(branchStatus, branchCompany, null, "tax_code");
        if (Single(companies.Where(c => Digits(c.TaxCode) is { Length: 10 or 13 } tax && headCodes.Contains(tax[..10]))) is ({ } taxStatus, var taxCompany))
            return new BankMatch(taxStatus, taxCompany, null, "tax_code");

        // 3. Company code or MISA customer code, as a whole word (at least 4 characters, so "AN" never matches).
        var words = compact.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var spacedText = " " + compact.Trim() + " ";
        if (Single(companies.Where(c => IsCode(c.Code, words, spacedText) || IsCode(c.ErpCustomerCode, words, spacedText))) is ({ } codeStatus, var codeCompany))
            return new BankMatch(codeStatus, codeCompany, null, "company_code");

        return new BankMatch(BankMatchStatuses.Unmatched, null, null, "no_rule");
    }

    private static (string? Status, Guid? Company) Single(IEnumerable<BankMatchCompany> candidates)
    {
        var ids = candidates.Select(c => c.Id).Distinct().Take(2).ToArray();
        return ids.Length switch
        {
            1 => (BankMatchStatuses.Matched, ids[0]),
            > 1 => (BankMatchStatuses.Ambiguous, null),
            _ => (null, null),
        };
    }

    /// <summary>"KH-ALPHA" matches "KH-ALPHA", "KH ALPHA" or "KHALPHA" as whole words; codes under 4 characters never match.</summary>
    private static bool IsCode(string code, HashSet<string> words, string spacedText)
    {
        var upper = (code ?? "").ToUpperInvariant();
        var joined = Separators().Replace(upper, "");
        if (joined.Length < 4) return false;
        var spaced = Separators().Replace(upper, " ").Trim();
        return words.Contains(joined) || spacedText.Contains(" " + spaced + " ", StringComparison.Ordinal);
    }

    private static string Digits(string value) => new((value ?? "").Where(char.IsAsciiDigit).ToArray());
}
