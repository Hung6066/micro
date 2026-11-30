using System.Text.Json;
using His.Hope.IdentityService.Application.Risk;

namespace His.Hope.IdentityService.Application.Assurance;

public sealed record AssuranceJourneyPolicy(
    string Id,
    string MinimumAssurance,
    IReadOnlyList<string> AllowedFactors,
    bool StepUpRequired,
    bool RequireFreshDevicePosture = false,
    bool AllowBreakGlass = false,
    int? MaxDurationMinutes = null,
    // Zero Trust 3.5 R1. MaxRiskBand (low | medium | high) is the highest sign-in risk band the
    // journey accepts without an extra action; a journey without it ignores risk. A medium band
    // above it requires a step-up; a high band above it gets HighRiskAction (step_up | deny).
    string? MaxRiskBand = null,
    string? HighRiskAction = null);

public sealed record AssuranceRecoveryPolicy(
    bool ForbidWeakFallbackForHighRisk,
    IReadOnlyList<string> AllowedRecoveryMethods,
    IReadOnlyList<string> ForbiddenRecoveryMethods);

public sealed record AssurancePolicyDocument(
    string Version,
    IReadOnlyList<string> ApprovedBy,
    IReadOnlyList<AssuranceJourneyPolicy> Journeys,
    AssuranceRecoveryPolicy Recovery);

public sealed record AssuranceEvaluationResult(
    bool Allowed,
    string JourneyId,
    string? RequiredAssurance,
    string? Reason,
    AssuranceRiskOutcome? Risk = null);

/// <summary>
/// What the risk policy of a journey asks for a session whose band is above the journey's
/// <c>maxRiskBand</c>. <paramref name="Enforced"/> is true only in Enforce mode and without a
/// waiver; otherwise the outcome is recorded and the request is not refused because of it.
/// </summary>
public sealed record AssuranceRiskOutcome(
    string Band,
    string Action,
    RiskPolicyMode Mode,
    bool Enforced,
    string? Waiver = null)
{
    public const string StepUpReason = "Risk step-up authentication required.";
    public const string DenyReason = "Denied by risk policy.";
}

public static class AssurancePolicyEvaluator
{
    public static AssurancePolicyDocument LoadFromJson(string json)
    {
        var document = JsonSerializer.Deserialize<AssurancePolicyDocument>(json, JsonOptions())
            ?? throw new InvalidOperationException("Assurance policy document is empty.");
        if (document.Journeys.Count == 0)
            throw new InvalidOperationException("Assurance policy must define at least one journey.");
        if (document.Journeys.Any(journey => journey.StepUpRequired && journey.AllowedFactors.Count == 0))
            throw new InvalidOperationException("Every step-up assurance journey must define allowed authentication factors.");
        foreach (var journey in document.Journeys)
            ValidateRiskPolicy(journey);
        return document;
    }

    public static AssuranceEvaluationResult Evaluate(
        AssurancePolicyDocument policy,
        string journeyId,
        string? currentAssurance,
        string? recoveryMethod = null,
        bool devicePostureFresh = false,
        bool isBreakGlass = false,
        bool authenticationFresh = true,
        string? currentFactor = null,
        string? riskBand = null,
        RiskPolicyMode riskMode = RiskPolicyMode.Report,
        bool riskStepUpCompleted = false,
        bool passkeyOverride = false)
    {
        var journey = policy.Journeys.FirstOrDefault(j =>
            string.Equals(j.Id, journeyId, StringComparison.OrdinalIgnoreCase));
        if (journey is null)
            return new AssuranceEvaluationResult(false, journeyId, null, "Unknown assurance journey.");

        if (journey.RequireFreshDevicePosture && !devicePostureFresh)
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance, "Fresh device posture required.");

        if (isBreakGlass && !journey.AllowBreakGlass)
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance, "Break-glass not permitted for journey.");

        if (journey.StepUpRequired && !authenticationFresh)
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance, "Fresh step-up authentication required.");

        if (!string.IsNullOrWhiteSpace(recoveryMethod) &&
            policy.Recovery.ForbiddenRecoveryMethods.Any(method =>
                string.Equals(method, recoveryMethod, StringComparison.OrdinalIgnoreCase)))
        {
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance, "Recovery method forbidden by policy.");
        }

        if (!string.IsNullOrWhiteSpace(recoveryMethod) &&
            policy.Recovery.AllowedRecoveryMethods.Count > 0 &&
            !policy.Recovery.AllowedRecoveryMethods.Any(method =>
                string.Equals(method, recoveryMethod, StringComparison.OrdinalIgnoreCase)))
        {
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance, "Recovery method is not allowed.");
        }

        if (string.IsNullOrWhiteSpace(currentAssurance) ||
            !MeetsMinimumAssurance(currentAssurance, journey.MinimumAssurance))
        {
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance, "Assurance below journey minimum.");
        }

        if (string.IsNullOrWhiteSpace(recoveryMethod) && journey.AllowedFactors.Count > 0 &&
            (string.IsNullOrWhiteSpace(currentFactor) ||
             !journey.AllowedFactors.Any(factor => string.Equals(factor, currentFactor, StringComparison.OrdinalIgnoreCase))))
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance, "Authentication factor is not allowed for this journey.");

        // Zero Trust 3.5 R1: risk is evaluated last, so the existing refusals keep their reasons.
        var risk = EvaluateRisk(journey, riskBand, riskMode, riskStepUpCompleted, passkeyOverride);
        if (risk is { Enforced: true })
            return new AssuranceEvaluationResult(false, journey.Id, journey.MinimumAssurance,
                risk.Action == RiskPolicyActions.Deny ? AssuranceRiskOutcome.DenyReason : AssuranceRiskOutcome.StepUpReason, risk);

        return new AssuranceEvaluationResult(true, journey.Id, journey.MinimumAssurance, null, risk);
    }

    /// <summary>
    /// The risk part of a journey decision. Returns null when nothing is asked: mode Off, a journey
    /// without <c>maxRiskBand</c>, an unknown band, or a band the journey accepts. In Report the
    /// outcome is returned with <c>Enforced=false</c>. A completed step-up waives a step-up; a fresh
    /// passkey waives a step-up or a deny, on a journey that allows break-glass only.
    /// </summary>
    public static AssuranceRiskOutcome? EvaluateRisk(
        AssuranceJourneyPolicy journey,
        string? riskBand,
        RiskPolicyMode riskMode,
        bool riskStepUpCompleted = false,
        bool passkeyOverride = false)
    {
        if (riskMode == RiskPolicyMode.Off || string.IsNullOrWhiteSpace(journey.MaxRiskBand) ||
            !RiskBands.TryParse(riskBand, out var band) || !RiskBands.TryParse(journey.MaxRiskBand, out var max) ||
            band <= max)
            return null;

        var action = band == RiskBand.High && string.Equals(journey.HighRiskAction, RiskPolicyActions.Deny, StringComparison.OrdinalIgnoreCase)
            ? RiskPolicyActions.Deny
            : RiskPolicyActions.StepUp;
        var waiver = passkeyOverride && journey.AllowBreakGlass ? RiskPolicyWaivers.PasskeyOverride
            : action == RiskPolicyActions.StepUp && riskStepUpCompleted ? RiskPolicyWaivers.StepUpCompleted
            : null;
        return new AssuranceRiskOutcome(RiskBands.Name(band), action, riskMode,
            Enforced: riskMode == RiskPolicyMode.Enforce && waiver is null, waiver);
    }

    private static void ValidateRiskPolicy(AssuranceJourneyPolicy journey)
    {
        if (journey.MaxRiskBand is null && journey.HighRiskAction is null)
            return;
        if (journey.MaxRiskBand is null || journey.HighRiskAction is null)
            throw new InvalidOperationException(
                $"Assurance journey '{journey.Id}' must define maxRiskBand and highRiskAction together.");
        if (!RiskBands.All.Contains(journey.MaxRiskBand, StringComparer.Ordinal))
            throw new InvalidOperationException(
                $"Assurance journey '{journey.Id}' has an invalid maxRiskBand '{journey.MaxRiskBand}' (low, medium or high).");
        if (!RiskPolicyActions.All.Contains(journey.HighRiskAction, StringComparer.Ordinal))
            throw new InvalidOperationException(
                $"Assurance journey '{journey.Id}' has an invalid highRiskAction '{journey.HighRiskAction}' (step_up or deny).");
    }

    internal static bool MeetsMinimumAssurance(string current, string minimum) =>
        AssuranceRank(current) >= AssuranceRank(minimum);

    private static int AssuranceRank(string level) => level.ToLowerInvariant() switch
    {
        "aal1" or "standard" => 1,
        "aal2" or "mfa" or "passkey" => 2,
        "aal3" or "mtls" => 3,
        _ => 0
    };

    private static JsonSerializerOptions JsonOptions() => new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
}
