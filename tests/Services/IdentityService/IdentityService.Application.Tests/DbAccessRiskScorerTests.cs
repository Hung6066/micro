using His.Hope.IdentityService.Application.DbAccess;
using Xunit;

namespace His.Hope.IdentityService.Application.Tests;

/// <summary>Design section 9: gateway risk events (Loki, contract 16.1) scored per person.</summary>
public sealed class DbAccessRiskScorerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);
    private static readonly DbAccessRiskOptions Options = new() { StepUpScore = 40, RevokeScore = 70 };

    private static DbAccessRiskEvent Event(string user, string risk, int score, string session = "s1", string grant = "g1") =>
        new(Now, user, $"{user}@example.test", grant, "osdb_x", risk, score, session, null);

    [Fact]
    public void Parses_the_gateway_risk_line_and_ignores_other_records()
    {
        const string line = """
            {"log_type":"db_access","record":"risk","time":"2026-11-30T14:59:00.000Z","grant_id":"g1","user_id":"u1",
             "email":"a@example.test","db":"osdb_x","level":"read","session_id":"s1","risk":"row_threshold","score":20,
             "detail":"6000 rows read in session (threshold 5000)","db_user":"v-human-x","lease_id":"database/creds/x/1"}
            """;
        var parsed = DbAccessRiskEvent.TryParse(line, Now);
        Assert.NotNull(parsed);
        Assert.Equal("row_threshold", parsed!.Risk);
        Assert.Equal(20, parsed.Score);
        Assert.Equal("u1", parsed.UserId);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 14, 59, 0, TimeSpan.Zero), parsed.Time);

        Assert.Null(DbAccessRiskEvent.TryParse("""{"log_type":"db_access","record":"session","user_id":"u1","grant_id":"g1","risk":"x"}""", Now));
        Assert.Null(DbAccessRiskEvent.TryParse("""{"log_type":"db_access","grant_id":"g1","statement_sha256":"aa"}""", Now));
        Assert.Null(DbAccessRiskEvent.TryParse("not json", Now));
        // No score in the line: the gateway's default for that signal.
        Assert.Equal(30, DbAccessRiskEvent.TryParse(
            """{"log_type":"db_access","record":"risk","user_id":"u1","grant_id":"g1","risk":"unmasked_secret"}""", Now)!.Score);
    }

    [Fact]
    public void Same_signal_in_one_session_counts_once_and_sessions_add_up()
    {
        var results = DbAccessRiskScorer.Score(
        [
            Event("u1", "off_hours", 10),
            Event("u1", "off_hours", 10),
            Event("u1", "export", 15),
            Event("u1", "export", 15, session: "s2"),
        ], Options);
        var user = Assert.Single(results);
        Assert.Equal(40, user.Score);
        Assert.Equal(DbAccessRiskAction.StepUp, user.Action);
        Assert.Equal(2, user.Reasons.Single(reason => reason.Risk == "export").Count);
    }

    [Fact]
    public void Thresholds_decide_step_up_and_revoke_per_person_and_cap_at_100()
    {
        var results = DbAccessRiskScorer.Score(
        [
            Event("low", "off_hours", 10),
            Event("high", "unmasked_secret", 30),
            Event("high", "repeated_blocks", 25),
            Event("high", "row_threshold", 20),
            Event("high", "secret_tables_streak", 20),
            Event("high", "export", 15, grant: "g2", session: "s9"),
        ], Options).ToDictionary(item => item.UserId);
        Assert.Equal(DbAccessRiskAction.None, results["low"].Action);
        Assert.Equal(100, results["high"].Score);
        Assert.Equal(DbAccessRiskAction.Revoke, results["high"].Action);
        Assert.Equal(["g1", "g2"], results["high"].GrantIds.OrderBy(id => id));
    }
}
