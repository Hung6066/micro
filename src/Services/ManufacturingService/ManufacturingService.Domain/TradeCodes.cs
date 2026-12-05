namespace His.Hope.ManufacturingService.Domain;

/// <summary>
/// Trade and tax identifiers on master data: Vietnam HS codes (AHTN, 8 digits) and Vietnam tax codes
/// (mã số thuế, MST).
/// </summary>
public static class TradeCodes
{
    /// <summary>
    /// Normalizes an 8-digit HS code to the dotted form <c>NNNN.NN.NN</c> stored on products and materials.
    /// Accepts the dotted form or the plain 8 digits (spaces ignored); returns null for anything else.
    /// </summary>
    public static string? NormalizeHsCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var compact = value.Trim().Replace(" ", "", StringComparison.Ordinal);
        string digits;
        if (compact.Length == 10 && compact[4] == '.' && compact[7] == '.')
            digits = string.Concat(compact.AsSpan(0, 4), compact.AsSpan(5, 2), compact.AsSpan(8, 2));
        else
            digits = compact;
        if (digits.Length != 8 || !digits.All(char.IsAsciiDigit)) return null;
        return $"{digits[..4]}.{digits[4..6]}.{digits[6..]}";
    }

    /// <summary>
    /// A Vietnam tax code: 10 digits (enterprise) or 10 digits, a hyphen and 3 digits (dependent unit /
    /// branch). Returns the trimmed value, or null when the format is wrong.
    /// </summary>
    public static string? NormalizeVietnamTaxCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        var valid = trimmed.Length switch
        {
            10 => trimmed.All(char.IsAsciiDigit),
            14 => trimmed[10] == '-' && trimmed[..10].All(char.IsAsciiDigit) && trimmed[11..].All(char.IsAsciiDigit),
            _ => false,
        };
        return valid ? trimmed : null;
    }
}
