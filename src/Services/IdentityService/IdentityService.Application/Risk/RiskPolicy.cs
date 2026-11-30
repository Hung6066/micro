using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;

namespace His.Hope.IdentityService.Application.Risk;

/// <summary>Zero Trust 3.5 R1: how the sign-in risk band is used by the assurance policy. The default is <see cref="Report"/>.</summary>
public enum RiskPolicyMode
{
    /// <summary>The band is not looked up and nothing is evaluated or recorded.</summary>
    Off,
    /// <summary>The outcome is computed and recorded (would step up / would deny); nothing is refused.</summary>
    Report,
    /// <summary>Journeys that declare <c>maxRiskBand</c> refuse: step-up required or denied.</summary>
    Enforce
}

/// <summary>Settings under <c>Security:RiskPolicy</c>, read on every use so a change applies without a restart.</summary>
public sealed class RiskPolicyOptions
{
    public const string SectionName = "Security:RiskPolicy";
    public const string ModeKey = SectionName + ":Mode";

    public RiskPolicyMode Mode { get; init; } = RiskPolicyMode.Report;

    /// <summary>How long the risk result of a sign-in is kept for its session (longer than the longest session).</summary>
    public int SessionScoreHours { get; init; } = 12;

    /// <summary>
    /// After a step-up was demanded, a session of that user that signed in later with MFA or a
    /// passkey counts as stepped up for this long (it is not asked again while its band is medium).
    /// </summary>
    public int StepUpValidHours { get; init; } = 12;

    /// <summary>
    /// On a journey with <c>allowBreakGlass</c>, a passkey sign-in at most this old lifts the risk
    /// step-up and the risk deny, so an incident responder is not locked out.
    /// </summary>
    public bool BreakGlassPasskeyOverride { get; init; } = true;

    public int PasskeyOverrideMaxAgeMinutes { get; init; } = 15;

    /// <summary>The same policy event for one session and journey is written at most once per interval.</summary>
    public int EventIntervalMinutes { get; init; } = 60;

    /// <summary>True when the value is absent (default applies) or names a mode.</summary>
    public static bool IsValidMode(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        (Enum.TryParse<RiskPolicyMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode) &&
         !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _));

    public static RiskPolicyMode ResolveMode(IConfiguration? configuration)
    {
        var value = configuration?[ModeKey];
        return !string.IsNullOrWhiteSpace(value) && IsValidMode(value)
            ? Enum.Parse<RiskPolicyMode>(value, ignoreCase: true)
            : RiskPolicyMode.Report;
    }

    public static RiskPolicyOptions From(IConfiguration? configuration)
    {
        if (configuration is null)
            return new RiskPolicyOptions();
        var section = configuration.GetSection(SectionName);
        var defaults = new RiskPolicyOptions();
        return new RiskPolicyOptions
        {
            Mode = ResolveMode(configuration),
            SessionScoreHours = Clamp(section, "SessionScoreHours", defaults.SessionScoreHours, 1, 72),
            StepUpValidHours = Clamp(section, "StepUpValidHours", defaults.StepUpValidHours, 1, 72),
            BreakGlassPasskeyOverride = !bool.TryParse(section["BreakGlassPasskeyOverride"], out var passkeyOverride) || passkeyOverride,
            PasskeyOverrideMaxAgeMinutes = Clamp(section, "PasskeyOverrideMaxAgeMinutes", defaults.PasskeyOverrideMaxAgeMinutes, 1, 240),
            EventIntervalMinutes = Clamp(section, "EventIntervalMinutes", defaults.EventIntervalMinutes, 1, 1440),
        };
    }

    private static int Clamp(IConfiguration section, string key, int fallback, int min, int max) =>
        int.TryParse(section[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, min, max)
            : fallback;
}

/// <summary>Values of the journey field <c>highRiskAction</c> and of a risk outcome's action.</summary>
public static class RiskPolicyActions
{
    public const string StepUp = "step_up";
    public const string Deny = "deny";
    public static readonly IReadOnlyList<string> All = [StepUp, Deny];
}

/// <summary>Why an action the policy asked for was not applied to this request.</summary>
public static class RiskPolicyWaivers
{
    /// <summary>The session signed in with MFA or a passkey after the step-up was demanded.</summary>
    public const string StepUpCompleted = "step_up_completed";
    /// <summary>A fresh passkey sign-in on a break-glass journey.</summary>
    public const string PasskeyOverride = "passkey_override";
}

/// <summary>SecurityEvent types written when the risk policy acts (R1). Report mode keeps the R0 would-act types.</summary>
public static class RiskPolicyEventTypes
{
    public const string StepUpRequired = "risk_policy_step_up_required";
    public const string Denied = "risk_policy_denied";
    public const string PasskeyOverride = "risk_policy_passkey_override";
    public const string NotEvaluated = "risk_policy_not_evaluated";

    public static readonly IReadOnlyList<string> Acted = [StepUpRequired, Denied, PasskeyOverride];
}

/// <summary>
/// The risk result of one sign-in, kept server-side for the session it created (key: user and
/// <c>auth_time</c>). It holds the score, the band and reason codes of that user's own sign-in only.
/// <see cref="Failed"/> marks a sign-in whose scoring failed, so the policy can report that it
/// could not be evaluated.
/// </summary>
public sealed record SessionRisk(
    int Score,
    string Band,
    IReadOnlyList<RiskEventReason> Reasons,
    DateTimeOffset ScoredAt,
    bool Failed = false)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    public static SessionRisk From(RiskAssessment assessment, DateTimeOffset scoredAt) =>
        new(assessment.Score, assessment.BandName,
            assessment.Reasons.Select(reason => new RiskEventReason(reason.Code, reason.Points)).ToArray(), scoredAt);

    public static SessionRisk ScoringFailed(DateTimeOffset at) => new(0, RiskBands.Low, [], at, Failed: true);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Throws <see cref="JsonException"/> on a malformed value; the caller fails open.</summary>
    public static SessionRisk Parse(string json)
    {
        var risk = JsonSerializer.Deserialize<SessionRisk>(json, Json)
            ?? throw new JsonException("Session risk record is empty.");
        if (!risk.Failed && !RiskBands.TryParse(risk.Band, out _))
            throw new JsonException("Session risk record has an unknown band.");
        return risk with { Band = risk.Band ?? RiskBands.Low, Reasons = risk.Reasons ?? [] };
    }
}

/// <summary>Server-side session risk (Redis in production). Callers treat every failure as "not evaluated" and allow.</summary>
public interface ISessionRiskStore
{
    Task SaveAsync(Guid userId, long authTime, SessionRisk risk, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>Null when the sign-in was never scored (for example an API login).</summary>
    Task<SessionRisk?> GetAsync(Guid userId, long authTime, CancellationToken cancellationToken = default);

    /// <summary>Remembers when a step-up was first demanded from the user (kept if one is already pending).</summary>
    Task DemandStepUpAsync(Guid userId, long demandedAt, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>Unix seconds of the pending step-up demand, or null.</summary>
    Task<long?> GetStepUpDemandAsync(Guid userId, CancellationToken cancellationToken = default);
}

public static class SessionRiskKeys
{
    public static string Session(Guid userId, long authTime) =>
        string.Create(CultureInfo.InvariantCulture, $"hishop:identity:risk:session:{userId:N}:{authTime}");

    public static string StepUpDemand(Guid userId) => $"hishop:identity:risk:step-up-demand:{userId:N}";
}

/// <summary>The policy part of <c>SecurityEvent.Details</c> for a risk policy event.</summary>
public sealed record RiskEventPolicy(
    string Journey,
    string? Action,
    string Mode,
    bool Enforced,
    string? Waiver = null,
    string? Reason = null);

/// <summary>Details of <c>risk_policy_not_evaluated</c>: there is no score to show.</summary>
public sealed record RiskPolicyNotEvaluatedDetails(RiskEventPolicy Policy)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}
