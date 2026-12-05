namespace His.Hope.ManufacturingService.Domain;

/// <summary>
/// GS1 identification keys (GS1 General Specifications, section 3 and 7.9): GTIN-8/12/13/14 and GLN,
/// all closed by the standard mod-10 check digit. Identifiers the tenant issues itself (product GTINs,
/// facility and warehouse GLNs) must also start with the tenant's GS1 company prefix; identifiers
/// received from suppliers may carry any prefix.
/// </summary>
public static class Gs1Identifiers
{
    public const int MinCompanyPrefixLength = 6;
    public const int MaxCompanyPrefixLength = 12;
    public const int Gtin13Length = 13;
    public const int GlnLength = 13;

    /// <summary>
    /// The GS1 mod-10 check digit of <paramref name="digitsWithoutCheck"/>: weights 3 and 1 alternate
    /// starting with 3 at the rightmost digit; the check digit brings the sum up to a multiple of ten.
    /// </summary>
    public static int ComputeCheckDigit(string digitsWithoutCheck)
    {
        ArgumentNullException.ThrowIfNull(digitsWithoutCheck);
        if (digitsWithoutCheck.Length == 0 || !IsDigits(digitsWithoutCheck))
            throw new ArgumentException("Only digits can carry a GS1 check digit.", nameof(digitsWithoutCheck));

        var sum = 0;
        for (var i = 0; i < digitsWithoutCheck.Length; i++)
        {
            var digit = digitsWithoutCheck[digitsWithoutCheck.Length - 1 - i] - '0';
            sum += i % 2 == 0 ? digit * 3 : digit;
        }

        return (10 - sum % 10) % 10;
    }

    /// <summary>True when the last digit of <paramref name="value"/> is the GS1 check digit of the others.</summary>
    public static bool HasValidCheckDigit(string? value) =>
        value is { Length: >= 2 } && IsDigits(value) && ComputeCheckDigit(value[..^1]) == value[^1] - '0';

    /// <summary>A GTIN-8, GTIN-12, GTIN-13 or GTIN-14 with a correct check digit.</summary>
    public static bool IsValidGtin(string? value) =>
        value is { Length: 8 or 12 or 13 or 14 } && HasValidCheckDigit(value);

    /// <summary>A 13-digit GLN with a correct check digit.</summary>
    public static bool IsValidGln(string? value) =>
        value is { Length: GlnLength } && HasValidCheckDigit(value);

    /// <summary>A GS1 company prefix: 6 to 12 digits.</summary>
    public static bool IsValidCompanyPrefix(string? value) =>
        value is { Length: >= MinCompanyPrefixLength and <= MaxCompanyPrefixLength } && IsDigits(value);

    /// <summary>
    /// True when the GTIN was allocated from <paramref name="companyPrefix"/>. The GTIN is read in its
    /// 14-digit form, where the company prefix starts after the indicator digit (GTIN-12 and GTIN-13 are
    /// left-padded with zeros). GTIN-8 has no company prefix, so it never matches.
    /// </summary>
    public static bool GtinHasCompanyPrefix(string? gtin, string? companyPrefix)
    {
        if (!IsValidGtin(gtin) || !IsValidCompanyPrefix(companyPrefix) || gtin!.Length == 8) return false;
        var gtin14 = gtin.PadLeft(14, '0');
        return gtin14.AsSpan(1).StartsWith(companyPrefix, StringComparison.Ordinal);
    }

    /// <summary>True when the GLN was allocated from <paramref name="companyPrefix"/>.</summary>
    public static bool GlnHasCompanyPrefix(string? gln, string? companyPrefix) =>
        IsValidGln(gln) && IsValidCompanyPrefix(companyPrefix) && gln!.StartsWith(companyPrefix!, StringComparison.Ordinal);

    /// <summary>
    /// Trims the value and drops spaces and hyphens people type to group digits; null or blank becomes
    /// null. Validation is separate, so a value with other characters is returned as typed.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
    }

    /// <summary>How many item references a GTIN-13 under this company prefix can have (10^(12 - prefix length)).</summary>
    public static long ItemReferenceCapacity(string companyPrefix)
    {
        if (!IsValidCompanyPrefix(companyPrefix)) throw new ArgumentException("Invalid GS1 company prefix.", nameof(companyPrefix));
        long capacity = 1;
        for (var i = 0; i < 12 - companyPrefix.Length; i++) capacity *= 10;
        return capacity;
    }

    /// <summary>The GTIN-13 for <paramref name="itemReference"/> under <paramref name="companyPrefix"/>, with its check digit.</summary>
    public static string ComposeGtin13(string companyPrefix, long itemReference)
    {
        var capacity = ItemReferenceCapacity(companyPrefix);
        if (itemReference < 0 || itemReference >= capacity)
            throw new ArgumentOutOfRangeException(nameof(itemReference), $"The item reference must be between 0 and {capacity - 1}.");
        var body = companyPrefix + itemReference.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(12 - companyPrefix.Length, '0');
        return body + ComputeCheckDigit(body).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The lowest free item reference under the company prefix, given the GTINs already in use, as a
    /// GTIN-13; null when every item reference is taken. GTINs of other prefixes are ignored.
    /// </summary>
    public static Gs1GtinSuggestion? SuggestNextGtin13(string companyPrefix, IEnumerable<string?> usedGtins)
    {
        var capacity = ItemReferenceCapacity(companyPrefix);
        var referenceLength = 12 - companyPrefix.Length;
        var used = new HashSet<long>();
        foreach (var gtin in usedGtins)
        {
            if (!GtinHasCompanyPrefix(gtin, companyPrefix)) continue;
            var gtin14 = gtin!.PadLeft(14, '0');
            var reference = gtin14.Substring(1 + companyPrefix.Length, referenceLength);
            used.Add(long.Parse(reference, System.Globalization.CultureInfo.InvariantCulture));
        }

        for (long reference = 0; reference < capacity; reference++)
        {
            if (used.Contains(reference)) continue;
            return new Gs1GtinSuggestion(
                ComposeGtin13(companyPrefix, reference),
                reference.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(referenceLength, '0'),
                used.Count,
                capacity);
        }

        return null;
    }

    private static bool IsDigits(string value)
    {
        foreach (var character in value)
            if (character is < '0' or > '9') return false;
        return true;
    }
}

/// <summary>A suggested GTIN-13, its item reference, and how many of the prefix's item references are already used.</summary>
public sealed record Gs1GtinSuggestion(string Gtin, string ItemReference, int UsedCount, long Capacity);
