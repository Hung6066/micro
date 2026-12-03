using System.Globalization;
using System.Text;

/// <summary>
/// CSV cells for spreadsheets, shared by the recall report (plan 2.3) and the list exports
/// (plan 2.4): comma separated, CRLF rows, UTF-8 with a byte order mark (so Excel reads
/// Vietnamese correctly). Text cells that a spreadsheet would run as a formula (starting with
/// <c>= + - @</c>, tab or CR) are prefixed with an apostrophe; numbers and times written through
/// <see cref="Number(decimal)"/>, <see cref="Time(DateTimeOffset?)"/> and friends are not, so a
/// negative quantity stays a number.
/// </summary>
internal static class ManufacturingCsv
{
    public const string LineEnd = "\r\n";
    private const string Separator = ",";

    /// <summary>The UTF-8 byte order mark written before the first row.</summary>
    public static ReadOnlyMemory<byte> Preamble { get; } = Encoding.UTF8.GetPreamble();

    /// <summary>A formatted number, date or time: written as is, never formula-guarded.</summary>
    public readonly record struct Raw(string Value);

    /// <summary>One CSV row (with its CRLF). Strings are guarded and quoted, <see cref="Raw"/> quoted, anything else empty.</summary>
    public static string Line(IEnumerable<object?> cells) =>
        string.Join(Separator, cells.Select(cell => cell switch
        {
            Raw raw => Quote(raw.Value),
            string text => Quote(GuardFormula(text)),
            _ => "",
        })) + LineEnd;

    public static string Line(params object?[] cells) => Line((IEnumerable<object?>)cells);

    public static Raw Number(decimal value) => new(value.ToString("0.###", CultureInfo.InvariantCulture));

    public static Raw Number(decimal? value) => new(value is { } number ? number.ToString("0.###", CultureInfo.InvariantCulture) : "");

    public static Raw Count(int value) => new(value.ToString(CultureInfo.InvariantCulture));

    public static Raw Time(DateTimeOffset? value) =>
        new(value is { } time ? time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "");

    public static Raw Date(DateOnly? value) =>
        new(value is { } date ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "");

    public static string GuardFormula(string value) =>
        value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;

    public static string Quote(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    /// <summary>A file-name-safe version of <paramref name="value"/> (ASCII letters, digits, '-' and '_').</summary>
    public static string SafeFileNamePart(string value) =>
        new(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
}
