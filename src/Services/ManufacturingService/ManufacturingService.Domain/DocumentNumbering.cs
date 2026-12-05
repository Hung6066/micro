using System.Globalization;

namespace His.Hope.ManufacturingService.Domain;

/// <summary>A document type that can draw numbers from the per-tenant generator.</summary>
public sealed record DocumentNumberType(string Key, string Prefix);

/// <summary>
/// Optional per-tenant document numbers <c>&lt;PREFIX&gt;-&lt;yyMM&gt;-&lt;seq4&gt;</c>, e.g. <c>PO-2612-0001</c>.
/// The sequence restarts every month and widens past 9999. Numbers stay free text on the documents:
/// the generator only proposes the next one, and users may still type their own.
/// </summary>
public static class DocumentNumbering
{
    /// <summary>
    /// Vietnam time (UTC+7, no daylight saving) decides the month, so a document raised just after
    /// local midnight on the 1st belongs to the new month.
    /// </summary>
    public static readonly TimeSpan PeriodOffset = TimeSpan.FromHours(7);

    public static readonly IReadOnlyList<DocumentNumberType> Types =
    [
        new("purchase-order", "PO"),
        new("production-order", "MO"),
        new("production-batch", "BATCH"),
        new("capa", "CAPA"),
        new("deviation", "DEV"),
        new("supplier-rfq", "RFQ"),
    ];

    public static DocumentNumberType? Find(string key) =>
        Types.FirstOrDefault(x => x.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The <c>yyMM</c> period of <paramref name="at"/> in Vietnam time.</summary>
    public static string Period(DateTimeOffset at) => at.ToOffset(PeriodOffset).ToString("yyMM", CultureInfo.InvariantCulture);

    public static string Format(string prefix, string period, long sequence)
    {
        if (sequence < 1) throw new ArgumentOutOfRangeException(nameof(sequence), "Sequences start at 1.");
        return $"{prefix}-{period}-{sequence.ToString("D4", CultureInfo.InvariantCulture)}";
    }
}
