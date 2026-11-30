using System.Text.Json;

namespace His.Hope.IdentityService.Application.DbAccess;

public enum DbAccessRiskMode
{
    /// <summary>The worker does not read risk events.</summary>
    Off,
    /// <summary>Scores and records what it would do; never demands a step-up or revokes.</summary>
    Report,
    /// <summary>Medium score demands a step-up (3.5); high score revokes the user's open grants (3.4).</summary>
    Enforce,
}

/// <summary>
/// Zero Trust 3.5/3.4 for database access (design section 9). db-access-gateway writes
/// <c>record:"risk"</c> events (off_hours, row_threshold, secret_tables_streak, export,
/// repeated_blocks, unmasked_secret) to Loki only (contract 16.1); IdentityService reads them,
/// scores each person over a sliding window and acts on the score.
/// </summary>
public sealed class DbAccessRiskOptions
{
    public const string SectionName = "DbAccess:Risk";

    public DbAccessRiskMode Mode { get; set; } = DbAccessRiskMode.Report;
    public int PollSeconds { get; set; } = 60;
    public int WindowMinutes { get; set; } = 60;
    /// <summary>Score at which a step-up is demanded on the next sensitive action.</summary>
    public int StepUpScore { get; set; } = 40;
    /// <summary>Score at which the person's open grants are revoked.</summary>
    public int RevokeScore { get; set; } = 70;
    public string Tenant { get; set; } = "openship-access-audit";
    public string LogQl { get; set; } =
        "{job=\"openship-access-audit\", component=\"db-access-gateway\"} |= \"\\\"record\\\":\\\"risk\\\"\"";
    public int Limit { get; set; } = 2000;
}

/// <summary>One gateway risk event (its stdout JSON line).</summary>
public sealed record DbAccessRiskEvent(
    DateTimeOffset Time, string UserId, string? Email, string GrantId, string Db, string Risk, int Score, string? SessionId, string? Detail)
{
    public static readonly IReadOnlyDictionary<string, int> DefaultScores = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["off_hours"] = 10,
        ["export"] = 15,
        ["row_threshold"] = 20,
        ["secret_tables_streak"] = 20,
        ["repeated_blocks"] = 25,
        ["unmasked_secret"] = 30,
    };

    /// <summary>Null for anything that is not a well-formed <c>log_type=db_access, record=risk</c> line.</summary>
    public static DbAccessRiskEvent? TryParse(string line, DateTimeOffset lokiTime)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                Str(root, "log_type") != "db_access" || Str(root, "record") != "risk")
                return null;
            var userId = Str(root, "user_id");
            var risk = Str(root, "risk");
            var grantId = Str(root, "grant_id");
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(risk) || string.IsNullOrWhiteSpace(grantId))
                return null;
            var known = DefaultScores.TryGetValue(risk, out var defaultScore);
            var score = root.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var parsed)
                ? Math.Clamp(parsed, 0, 100)
                : known ? defaultScore : 10;
            var time = DateTimeOffset.TryParse(Str(root, "time"), out var at) ? at : lokiTime;
            return new DbAccessRiskEvent(time, userId, Str(root, "email"), grantId, Str(root, "db") ?? "", risk, score,
                Str(root, "session_id"), Str(root, "detail"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public enum DbAccessRiskAction
{
    None,
    StepUp,
    Revoke,
}

public sealed record DbAccessRiskReason(string Risk, int Points, int Count);

public sealed record DbAccessUserRisk(
    string UserId, string? Email, int Score, DbAccessRiskAction Action, IReadOnlyList<DbAccessRiskReason> Reasons,
    IReadOnlyList<string> GrantIds, DateTimeOffset LatestEvent);

public static class DbAccessRiskScorer
{
    /// <summary>
    /// Score per person over the events given (the caller passes one window). The same signal
    /// repeated in one gateway session counts once; different sessions or grants add up. Capped at 100.
    /// </summary>
    public static IReadOnlyList<DbAccessUserRisk> Score(IEnumerable<DbAccessRiskEvent> events, DbAccessRiskOptions options)
    {
        var results = new List<DbAccessUserRisk>();
        foreach (var user in events.GroupBy(item => item.UserId, StringComparer.OrdinalIgnoreCase))
        {
            var distinct = user
                .GroupBy(item => (item.Risk, Key: item.SessionId ?? item.GrantId))
                .Select(group => group.OrderByDescending(item => item.Score).First())
                .ToList();
            var reasons = distinct.GroupBy(item => item.Risk)
                .Select(group => new DbAccessRiskReason(group.Key, group.Sum(item => item.Score), group.Count()))
                .OrderByDescending(item => item.Points).ThenBy(item => item.Risk, StringComparer.Ordinal)
                .ToArray();
            var score = Math.Min(100, reasons.Sum(item => item.Points));
            var action = score >= options.RevokeScore ? DbAccessRiskAction.Revoke
                : score >= options.StepUpScore ? DbAccessRiskAction.StepUp
                : DbAccessRiskAction.None;
            results.Add(new DbAccessUserRisk(user.Key, user.Select(item => item.Email).FirstOrDefault(email => email is not null),
                score, action, reasons, user.Select(item => item.GrantId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                user.Max(item => item.Time)));
        }
        return results;
    }
}
