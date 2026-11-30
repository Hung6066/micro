using System.Security.Claims;
using His.Hope.IdentityService.Application.Assurance;
using His.Hope.IdentityService.Application.Risk;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace His.Hope.IdentityService.Application.Tests;

/// <summary>Zero Trust 3.5 R1: the risk band in the assurance policy (maxRiskBand / highRiskAction).</summary>
public sealed class RiskPolicyEvaluatorTests
{
    private static string PolicyJson(string adminWriteRisk = "\"maxRiskBand\": \"low\", \"highRiskAction\": \"deny\"") => $$"""
        {
          "version": "1.0",
          "approvedBy": ["Security"],
          "journeys": [
            { "id": "admin-read", "minimumAssurance": "aal1", "allowedFactors": ["password", "mfa"], "stepUpRequired": false },
            { "id": "admin-write", "minimumAssurance": "aal2", "allowedFactors": ["passkey", "mfa"], "stepUpRequired": true, {{adminWriteRisk}} },
            { "id": "soft-write", "minimumAssurance": "aal2", "allowedFactors": ["passkey", "mfa"], "stepUpRequired": true,
              "maxRiskBand": "low", "highRiskAction": "step_up" },
            { "id": "tolerant-write", "minimumAssurance": "aal2", "allowedFactors": ["passkey", "mfa"], "stepUpRequired": true,
              "maxRiskBand": "medium", "highRiskAction": "deny" },
            { "id": "break-glass", "minimumAssurance": "aal2", "allowedFactors": ["mfa", "passkey"], "stepUpRequired": true,
              "allowBreakGlass": true, "maxRiskBand": "low", "highRiskAction": "deny" }
          ],
          "recovery": { "forbidWeakFallbackForHighRisk": true, "allowedRecoveryMethods": ["passkey"], "forbiddenRecoveryMethods": [] }
        }
        """;

    private static readonly AssurancePolicyDocument Policy = AssurancePolicyEvaluator.LoadFromJson(PolicyJson());

    private static AssuranceEvaluationResult Evaluate(
        string journey, string? band, RiskPolicyMode mode, bool stepUpCompleted = false, bool passkeyOverride = false, bool isBreakGlass = false) =>
        AssurancePolicyEvaluator.Evaluate(Policy, journey, "aal2", currentFactor: "mfa", isBreakGlass: isBreakGlass,
            riskBand: band, riskMode: mode, riskStepUpCompleted: stepUpCompleted, passkeyOverride: passkeyOverride);

    [Theory]
    // journey, band, expected action (null = the policy asks nothing)
    [InlineData("admin-write", "low", null)]
    [InlineData("admin-write", "medium", "step_up")]
    [InlineData("admin-write", "high", "deny")]
    [InlineData("soft-write", "medium", "step_up")]
    [InlineData("soft-write", "high", "step_up")]
    [InlineData("tolerant-write", "medium", null)]
    [InlineData("tolerant-write", "high", "deny")]
    [InlineData("admin-read", "high", null)] // a journey without the fields ignores risk
    [InlineData("admin-write", null, null)] // no score for the session
    [InlineData("admin-write", "extreme", null)] // unknown band
    public void Each_band_gets_the_journey_action_in_every_mode(string journey, string? band, string? action)
    {
        var off = Evaluate(journey, band, RiskPolicyMode.Off);
        Assert.True(off.Allowed);
        Assert.Null(off.Risk);

        var report = Evaluate(journey, band, RiskPolicyMode.Report);
        Assert.True(report.Allowed);
        Assert.Null(report.Reason);
        Assert.Equal(action, report.Risk?.Action);
        Assert.False(report.Risk?.Enforced ?? false);

        var enforce = Evaluate(journey, band, RiskPolicyMode.Enforce);
        Assert.Equal(action is null, enforce.Allowed);
        Assert.Equal(action, enforce.Risk?.Action);
        if (action is not null)
        {
            Assert.True(enforce.Risk!.Enforced);
            Assert.Equal(band, enforce.Risk.Band);
            Assert.Equal(RiskPolicyMode.Enforce, enforce.Risk.Mode);
            Assert.Equal(action == "deny" ? AssuranceRiskOutcome.DenyReason : AssuranceRiskOutcome.StepUpReason, enforce.Reason);
        }
    }

    [Fact]
    public void Risk_defaults_to_no_band_so_existing_callers_are_unchanged()
    {
        var result = AssurancePolicyEvaluator.Evaluate(Policy, "admin-write", "aal2", currentFactor: "mfa");
        Assert.True(result.Allowed);
        Assert.Null(result.Risk);
    }

    [Fact]
    public void A_completed_step_up_lifts_a_step_up_but_never_a_deny()
    {
        var medium = Evaluate("admin-write", "medium", RiskPolicyMode.Enforce, stepUpCompleted: true);
        Assert.True(medium.Allowed);
        Assert.Equal(RiskPolicyWaivers.StepUpCompleted, medium.Risk!.Waiver);
        Assert.False(medium.Risk.Enforced);

        var high = Evaluate("admin-write", "high", RiskPolicyMode.Enforce, stepUpCompleted: true);
        Assert.False(high.Allowed);
        Assert.Equal(RiskPolicyActions.Deny, high.Risk!.Action);
        Assert.Null(high.Risk.Waiver);
    }

    [Fact]
    public void A_fresh_passkey_lifts_the_deny_on_a_break_glass_journey_only()
    {
        var breakGlass = Evaluate("break-glass", "high", RiskPolicyMode.Enforce, passkeyOverride: true, isBreakGlass: true);
        Assert.True(breakGlass.Allowed);
        Assert.Equal(RiskPolicyActions.Deny, breakGlass.Risk!.Action);
        Assert.Equal(RiskPolicyWaivers.PasskeyOverride, breakGlass.Risk.Waiver);

        var withoutPasskey = Evaluate("break-glass", "high", RiskPolicyMode.Enforce, isBreakGlass: true);
        Assert.False(withoutPasskey.Allowed);
        Assert.Equal(AssuranceRiskOutcome.DenyReason, withoutPasskey.Reason);

        var adminWrite = Evaluate("admin-write", "high", RiskPolicyMode.Enforce, passkeyOverride: true);
        Assert.False(adminWrite.Allowed);
        Assert.Null(adminWrite.Risk!.Waiver);
    }

    [Fact]
    public void Existing_refusals_come_first_and_keep_their_reason()
    {
        var result = AssurancePolicyEvaluator.Evaluate(Policy, "admin-write", "aal1", currentFactor: "password",
            riskBand: "high", riskMode: RiskPolicyMode.Enforce);
        Assert.False(result.Allowed);
        Assert.Equal("Assurance below journey minimum.", result.Reason);
        Assert.Null(result.Risk);
    }

    [Fact]
    public void Service_passes_the_band_through_and_evaluates_risk_alone_for_a_bypassing_host()
    {
        var service = new AssurancePolicyService(Policy);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("amr", "mfa"),
            new Claim("auth_time", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ], "test"));

        Assert.True(service.EvaluateJourney(principal, "admin-write").Allowed);
        Assert.True(service.EvaluateJourney(principal, "admin-write", riskBand: "medium", riskMode: RiskPolicyMode.Report).Allowed);
        var stepUp = service.EvaluateJourney(principal, "admin-write", riskBand: "medium", riskMode: RiskPolicyMode.Enforce);
        Assert.False(stepUp.Allowed);
        Assert.Equal(RiskPolicyActions.StepUp, stepUp.Risk!.Action);

        Assert.False(service.EvaluateJourneyRisk("admin-write", "high", RiskPolicyMode.Enforce).Allowed);
        Assert.True(service.EvaluateJourneyRisk("admin-write", "high", RiskPolicyMode.Report).Allowed);
        Assert.Equal(RiskPolicyActions.Deny, service.EvaluateJourneyRisk("admin-write", "high", RiskPolicyMode.Report).Risk!.Action);
        Assert.True(service.EvaluateJourneyRisk("admin-read", "high", RiskPolicyMode.Enforce).Allowed);
        Assert.True(service.EvaluateJourneyRisk("unknown", "high", RiskPolicyMode.Enforce).Allowed);
    }

    [Theory]
    [InlineData("\"maxRiskBand\": \"extreme\", \"highRiskAction\": \"deny\"", "maxRiskBand")]
    [InlineData("\"maxRiskBand\": \"Low\", \"highRiskAction\": \"deny\"", "maxRiskBand")]
    [InlineData("\"maxRiskBand\": \"\", \"highRiskAction\": \"deny\"", "maxRiskBand")]
    [InlineData("\"maxRiskBand\": \"low\", \"highRiskAction\": \"block\"", "highRiskAction")]
    [InlineData("\"maxRiskBand\": \"low\", \"highRiskAction\": \"stepup\"", "highRiskAction")]
    [InlineData("\"maxRiskBand\": \"low\"", "together")]
    [InlineData("\"highRiskAction\": \"deny\"", "together")]
    public void Loader_refuses_an_invalid_risk_policy(string fields, string expectedInMessage)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => AssurancePolicyEvaluator.LoadFromJson(PolicyJson(fields)));
        Assert.Contains("admin-write", exception.Message);
        Assert.Contains(expectedInMessage, exception.Message);
    }

    [Fact]
    public void Loader_reads_the_risk_fields_and_leaves_other_journeys_without_them()
    {
        var adminWrite = Policy.Journeys.Single(journey => journey.Id == "admin-write");
        Assert.Equal("low", adminWrite.MaxRiskBand);
        Assert.Equal("deny", adminWrite.HighRiskAction);
        var adminRead = Policy.Journeys.Single(journey => journey.Id == "admin-read");
        Assert.Null(adminRead.MaxRiskBand);
        Assert.Null(adminRead.HighRiskAction);
    }

    [Fact]
    public void Shipped_policy_enables_risk_on_admin_write_and_break_glass_only()
    {
        var policy = AssurancePolicyEvaluator.LoadFromJson(File.ReadAllText(FindShippedPolicy()));
        var withRisk = policy.Journeys.Where(journey => journey.MaxRiskBand is not null).Select(journey => journey.Id).Order().ToArray();
        Assert.Equal(new[] { "admin-write", "break-glass" }, withRisk);
        Assert.All(policy.Journeys.Where(journey => journey.MaxRiskBand is not null), journey =>
        {
            Assert.Equal(RiskBands.Low, journey.MaxRiskBand);
            Assert.Equal(RiskPolicyActions.Deny, journey.HighRiskAction);
        });
        Assert.True(policy.Journeys.Single(journey => journey.Id == "break-glass").AllowBreakGlass);
    }

    [Theory]
    [InlineData(null, RiskPolicyMode.Report)]
    [InlineData("", RiskPolicyMode.Report)]
    [InlineData("Off", RiskPolicyMode.Off)]
    [InlineData("report", RiskPolicyMode.Report)]
    [InlineData("ENFORCE", RiskPolicyMode.Enforce)]
    [InlineData("Enforced", RiskPolicyMode.Report)] // unknown: the default, never Enforce by accident
    [InlineData("2", RiskPolicyMode.Report)] // a number is not a mode
    public void Mode_defaults_to_report(string? value, RiskPolicyMode expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [RiskPolicyOptions.ModeKey] = value })
            .Build();
        Assert.Equal(expected, RiskPolicyOptions.ResolveMode(configuration));
        Assert.Equal(expected, RiskPolicyOptions.From(configuration).Mode);
        Assert.Equal(value is null or "" or "Off" or "report" or "ENFORCE", RiskPolicyOptions.IsValidMode(value));
    }

    [Fact]
    public void Options_have_the_documented_defaults_and_clamp_bad_values()
    {
        var defaults = RiskPolicyOptions.From(null);
        Assert.Equal(RiskPolicyMode.Report, defaults.Mode);
        Assert.Equal(12, defaults.SessionScoreHours);
        Assert.Equal(12, defaults.StepUpValidHours);
        Assert.True(defaults.BreakGlassPasskeyOverride);
        Assert.Equal(15, defaults.PasskeyOverrideMaxAgeMinutes);
        Assert.Equal(60, defaults.EventIntervalMinutes);

        var configured = RiskPolicyOptions.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Security:RiskPolicy:SessionScoreHours"] = "0",
            ["Security:RiskPolicy:StepUpValidHours"] = "1000",
            ["Security:RiskPolicy:BreakGlassPasskeyOverride"] = "false",
            ["Security:RiskPolicy:PasskeyOverrideMaxAgeMinutes"] = "abc",
            ["Security:RiskPolicy:EventIntervalMinutes"] = "5",
        }).Build());
        Assert.Equal(1, configured.SessionScoreHours);
        Assert.Equal(72, configured.StepUpValidHours);
        Assert.False(configured.BreakGlassPasskeyOverride);
        Assert.Equal(15, configured.PasskeyOverrideMaxAgeMinutes);
        Assert.Equal(5, configured.EventIntervalMinutes);
    }

    [Fact]
    public void Session_risk_round_trips_and_rejects_a_malformed_record()
    {
        var scoredAt = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var assessment = new RiskScorer(new RiskScoringOptions()).Score(new RiskSignals { FailedPasswordAttempts = 1, UnfamiliarDevice = true });
        var parsed = SessionRisk.Parse(SessionRisk.From(assessment, scoredAt).ToJson());
        Assert.Equal(30, parsed.Score);
        Assert.Equal(RiskBands.Medium, parsed.Band);
        Assert.Equal(scoredAt, parsed.ScoredAt);
        Assert.False(parsed.Failed);
        Assert.Equal([RiskReasonCodes.FailedPassword, RiskReasonCodes.UnfamiliarDevice], parsed.Reasons.Select(reason => reason.Code));

        var low = SessionRisk.Parse(SessionRisk.From(new RiskAssessment(0, RiskBand.Low, []), scoredAt).ToJson());
        Assert.Equal(0, low.Score);
        Assert.Equal(RiskBands.Low, low.Band);
        Assert.True(SessionRisk.Parse(SessionRisk.ScoringFailed(scoredAt).ToJson()).Failed);

        Assert.ThrowsAny<System.Text.Json.JsonException>(() => SessionRisk.Parse("{\"band\":\"extreme\"}"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => SessionRisk.Parse("not json"));
    }

    [Fact]
    public void Policy_event_details_keep_the_risk_shape_the_risk_page_reads()
    {
        var details = new RiskEventDetails(
            new RiskEventRisk(35, RiskBands.Medium, [new RiskEventReason(RiskReasonCodes.UnfamiliarDevice, 20)]),
            "203.0.113.0/24", ["pwd", "mfa"], "enforced",
            new RiskEventPolicy("admin-write", RiskPolicyActions.StepUp, "enforce", true));
        var json = details.ToJson();
        Assert.Contains(RiskEventDetails.BandMarker(RiskBand.Medium), json);
        Assert.Contains("\"policy\":{\"journey\":\"admin-write\",\"action\":\"step_up\",\"mode\":\"enforce\",\"enforced\":true}", json);

        var parsed = RiskEventDetails.TryParse(json)!;
        Assert.Equal("admin-write", parsed.Policy!.Journey);
        Assert.Equal(35, parsed.Risk.Score);
        // R0 events have no policy part and still parse.
        Assert.Null(RiskEventDetails.TryParse(RiskEventDetails.From(new RiskAssessment(0, RiskBand.Low, []), null, null).ToJson())!.Policy);
    }

    private static string FindShippedPolicy()
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, "config", "assurance-policy.v1.json");
            if (File.Exists(candidate) && Directory.Exists(Path.Combine(current.FullName, "src")))
                return candidate;
        }
        throw new InvalidOperationException("config/assurance-policy.v1.json was not found.");
    }
}
