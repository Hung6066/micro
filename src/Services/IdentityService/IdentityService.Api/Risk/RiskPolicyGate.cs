using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using His.Hope.IdentityService.Api.Authorization;
using His.Hope.IdentityService.Application.Assurance;
using His.Hope.IdentityService.Application.Risk;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.SharedKernel.Protocol;

namespace His.Hope.IdentityService.Api.Risk;

/// <summary>
/// What the assurance policy needs to know about the risk of the calling session.
/// <see cref="Band"/> is null when the session has no usable score; the policy then asks nothing.
/// </summary>
public sealed record RiskGateContext(
    RiskPolicyMode Mode,
    Guid? UserId = null,
    long? AuthTime = null,
    SessionRisk? Risk = null,
    bool StepUpCompleted = false,
    bool PasskeyOverride = false,
    string? NotEvaluatedReason = null)
{
    public static readonly RiskGateContext None = new(RiskPolicyMode.Off);

    public string? Band => NotEvaluatedReason is null && Risk is { Failed: false } ? Risk.Band : null;
}

/// <summary>
/// Zero Trust 3.5 R1: reads the risk result of the caller's sign-in for the assurance policy and
/// records what the policy did with it. The lookup is one Redis read, made only for journeys that
/// declare <c>maxRiskBand</c>. It fails open: on any error the request is evaluated without a
/// band, a warning is logged and <c>risk_policy_not_evaluated</c> is recorded.
/// </summary>
public sealed class RiskPolicyGate(
    ISessionRiskStore store,
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<RiskPolicyGate> logger)
{
    public const string ScoringFailed = "scoring_failed";
    public const string LookupFailed = "lookup_failed";
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(2);
    private static readonly ConcurrentDictionary<(Guid User, long AuthTime, string Journey, string EventType), DateTimeOffset> LastWritten = new();

    public async Task<RiskGateContext> ResolveAsync(HttpContext context, AssuranceJourneyPolicy? journey)
    {
        var options = RiskPolicyOptions.From(configuration);
        if (options.Mode == RiskPolicyMode.Off || journey is null || string.IsNullOrWhiteSpace(journey.MaxRiskBand))
            return RiskGateContext.None;
        if (!TryIdentifySession(context.User, out var userId, out var authTime))
            return new RiskGateContext(options.Mode);

        try
        {
            var risk = await store.GetAsync(userId, authTime, context.RequestAborted).WaitAsync(LookupTimeout, context.RequestAborted);
            if (risk is null)
                return new RiskGateContext(options.Mode, userId, authTime);
            if (risk.Failed)
            {
                logger.LogWarning(
                    "Risk policy for journey {Journey}: the sign-in of {UserId} was not scored; request allowed (mode {Mode}).",
                    journey.Id, userId, options.Mode);
                return new RiskGateContext(options.Mode, userId, authTime, risk, NotEvaluatedReason: ScoringFailed);
            }
            if (AssurancePolicyEvaluator.EvaluateRisk(journey, risk.Band, options.Mode) is null)
                return new RiskGateContext(options.Mode, userId, authTime, risk);

            var passkeyOverride = options.BreakGlassPasskeyOverride && journey.AllowBreakGlass &&
                AssuranceClaimResolver.ResolveFactors(context.User).Contains("passkey") &&
                AssuranceClaimResolver.HasFreshAuthentication(context.User, options.PasskeyOverrideMaxAgeMinutes, clock.GetUtcNow());
            var demandedAt = await store.GetStepUpDemandAsync(userId, context.RequestAborted).WaitAsync(LookupTimeout, context.RequestAborted);
            var stepUpCompleted = demandedAt is { } demanded && authTime > demanded && StepUpAuthenticationGuard.HasMfa(context.User);
            return new RiskGateContext(options.Mode, userId, authTime, risk, stepUpCompleted, passkeyOverride);
        }
        catch (Exception exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(exception,
                "Risk policy for journey {Journey}: the session risk of {UserId} could not be read; request allowed (mode {Mode}).",
                journey.Id, userId, options.Mode);
            return new RiskGateContext(options.Mode, userId, authTime, NotEvaluatedReason: LookupFailed);
        }
    }

    /// <summary>Writes the security event of the decision and remembers a demanded step-up. Never throws.</summary>
    public async Task RecordAsync(HttpContext context, AssuranceEvaluationResult evaluation, RiskGateContext input)
    {
        if (input.UserId is not { } userId || input.AuthTime is not { } authTime)
            return;
        try
        {
            var options = RiskPolicyOptions.From(configuration);
            var mode = input.Mode.ToString().ToLowerInvariant();
            if (input.NotEvaluatedReason is { } notEvaluated)
            {
                if (ShouldWrite(userId, authTime, evaluation.JourneyId, RiskPolicyEventTypes.NotEvaluated, options))
                    await WriteAsync(context, userId, RiskPolicyEventTypes.NotEvaluated, "warning",
                        new RiskPolicyNotEvaluatedDetails(new RiskEventPolicy(evaluation.JourneyId, null, mode, false, Reason: notEvaluated)).ToJson(),
                        null, null);
                return;
            }

            if (input.Risk is { } scored)
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordRiskDecision(evaluation.JourneyId, scored.Band,
                    evaluation.Risk is { Waiver: null } decided ? decided.Action : "allow", mode);
            if (evaluation.Risk is not { } outcome || input.Risk is not { } risk)
                return;
            string eventType;
            if (outcome.Waiver == RiskPolicyWaivers.StepUpCompleted)
                return;
            if (outcome.Waiver == RiskPolicyWaivers.PasskeyOverride)
            {
                // Only a lifted deny in Enforce is an action worth an event.
                if (outcome.Mode != RiskPolicyMode.Enforce || outcome.Action != RiskPolicyActions.Deny)
                    return;
                eventType = RiskPolicyEventTypes.PasskeyOverride;
            }
            else if (outcome.Enforced)
            {
                eventType = outcome.Action == RiskPolicyActions.Deny ? RiskPolicyEventTypes.Denied : RiskPolicyEventTypes.StepUpRequired;
                if (outcome.Action == RiskPolicyActions.StepUp)
                    await store.DemandStepUpAsync(userId, clock.GetUtcNow().ToUnixTimeSeconds(),
                        TimeSpan.FromHours(options.StepUpValidHours)).WaitAsync(LookupTimeout);
            }
            else
            {
                eventType = outcome.Action == RiskPolicyActions.Deny ? RiskEventTypes.WouldDeny : RiskEventTypes.WouldStepUp;
            }

            if (outcome.Enforced)
                logger.LogWarning(
                    "Risk policy {Action} on journey {Journey} for {UserId}: band {Band}, score {Score} (mode {Mode}).",
                    outcome.Action, evaluation.JourneyId, userId, outcome.Band, risk.Score, input.Mode);
            if (!ShouldWrite(userId, authTime, evaluation.JourneyId, eventType, options))
                return;

            var methods = context.User.FindAll(HisHopeProtocolConstants.Claims.AuthenticationMethod)
                .Select(claim => claim.Value).Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
            var details = new RiskEventDetails(
                new RiskEventRisk(risk.Score, risk.Band, risk.Reasons),
                IpPrefix.From(context.Connection.RemoteIpAddress),
                methods,
                outcome.Enforced ? "enforced" : outcome.Waiver ?? "report_only",
                new RiskEventPolicy(evaluation.JourneyId, outcome.Action, mode, outcome.Enforced, outcome.Waiver));
            await WriteAsync(context, userId, eventType, "warning", details.ToJson(), risk.Score, risk.Band);
            if (!outcome.Enforced)
                logger.LogInformation(
                    "Risk policy {EventType} on journey {Journey} for {UserId}: band {Band}, score {Score} (mode {Mode}).",
                    eventType, evaluation.JourneyId, userId, outcome.Band, risk.Score, input.Mode);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Risk policy event for journey {Journey} of {UserId} could not be recorded.",
                evaluation.JourneyId, userId);
        }
    }

    /// <summary>A session the sign-in hook can have scored: a user id and the <c>auth_time</c> of its sign-in.</summary>
    internal static bool TryIdentifySession(ClaimsPrincipal principal, out Guid userId, out long authTime)
    {
        authTime = 0;
        var subject = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? principal.FindFirst("sub")?.Value;
        return Guid.TryParse(subject, out userId) &&
            long.TryParse(principal.FindFirst("auth_time")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out authTime) &&
            authTime > 0;
    }

    private async Task WriteAsync(
        HttpContext context, Guid userId, string eventType, string severity, string details, int? score, string? band)
    {
        var userName = context.User.Identity?.Name
            ?? context.User.FindFirst("preferred_username")?.Value
            ?? context.User.FindFirst(ClaimTypes.Email)?.Value;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        // The prefix only, never the raw address (same rule as the sign-in risk events).
        SecurityEventWriter.Stage(db, userId, userName, eventType, severity,
            IpPrefix.From(context.Connection.RemoteIpAddress), context.Request.Headers.UserAgent.ToString(), null,
            details, score, band);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private bool ShouldWrite(Guid userId, long authTime, string journey, string eventType, RiskPolicyOptions options)
    {
        var now = clock.GetUtcNow();
        var key = (userId, authTime, journey, eventType);
        if (LastWritten.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(options.EventIntervalMinutes))
            return false;
        if (LastWritten.Count > 10_000)
            LastWritten.Clear();
        LastWritten[key] = now;
        return true;
    }
}
