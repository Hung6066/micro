namespace His.Hope.CommerceService.Application;

/// <summary>
/// Optimistic concurrency for operator edits: the version (Postgres <c>xmin</c>) the client last read,
/// taken from <c>If-Match</c> and applied by persistence to exactly that row. A row changed since then
/// fails the save with <c>409 concurrency_conflict</c> instead of overwriting the other person's change.
/// No <c>If-Match</c> keeps the previous behaviour (still safe against races inside one save).
/// </summary>
public static class CommerceExpectedVersion
{
    private static readonly AsyncLocal<(Guid Id, uint Version)?> Current = new();

    /// <summary>The version the client expects for <paramref name="id"/>, if it sent one.</summary>
    public static uint? For(Guid id) => Current.Value is { } value && value.Id == id ? value.Version : null;

    public static IDisposable Begin(Guid id, uint version)
    {
        var previous = Current.Value;
        Current.Value = (id, version);
        return new Restore(previous);
    }

    /// <summary>Parses <c>If-Match: "123"</c> (or W/"123"); null for a missing header or <c>*</c>, false for a malformed one.</summary>
    public static bool TryParseIfMatch(string? header, out uint? version)
    {
        version = null;
        var value = header?.Trim();
        if (string.IsNullOrEmpty(value) || value == "*") return true;
        if (value.StartsWith("W/", StringComparison.Ordinal)) value = value[2..];
        value = value.Trim('"');
        if (!uint.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            return false;
        version = parsed;
        return true;
    }

    public static string ETag(uint version) => $"\"{version}\"";

    private sealed class Restore((Guid, uint)? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
