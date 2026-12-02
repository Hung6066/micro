using His.Hope.IdentityService.Api.Risk;
using His.Hope.IdentityService.Application.Assurance;
using His.Hope.IdentityService.Application.Risk;
using His.Hope.AspNetCore.ProblemDetails;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc;

namespace His.Hope.IdentityService.Api.Middleware;

public sealed class AssurancePolicyMiddleware(RequestDelegate next, IHostEnvironment environment)
{
    private static readonly HashSet<string> MutatingMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Post, HttpMethods.Put, HttpMethods.Patch, HttpMethods.Delete
    };

    /// <summary>
    /// SQL console calls on an approved database access grant (open/close a gateway session, query, explain,
    /// cancel, commit, rollback, export). Exempt from the 15-minute admin-write step-up (user decision,
    /// 2026-12-01): a grant lasts up to 4 hours and was approved with a fresh MFA (a passkey on secret
    /// databases); every call still needs the caller's own active grant and an MFA sign-in (the BFF mints the
    /// gateway token only then), and the gateway checks, limits, masks and audits each statement.
    /// Requesting, approving and revoking grants, catalog and masking changes and saved queries stay admin-write.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex DbAccessConsoleSession = new(
        "^/api/v1/admin/db-access/grants/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/sessions" +
        "(/[A-Za-z0-9_-]{1,128}(/(query|explain|cancel|commit|rollback|export|rows|normalize|index-advisor|ai))?)?/?$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(100));

    public async Task InvokeAsync(HttpContext context, AssurancePolicyService assurancePolicy)
    {
        // Integration tests exercise endpoint contracts with a password-only
        // session. Production and staging always enforce the configured
        // assurance policy; the Testing host has dedicated evaluator tests.
        // The Testing host still runs the risk part (Zero Trust 3.5 R1) below.
        var assuranceBypassed = environment.IsEnvironment("Testing");

        if (context.User.Identity?.IsAuthenticated != true ||
            !MutatingMethods.Contains(context.Request.Method))
        {
            await next(context);
            return;
        }

        var path = context.Request.Path.Value ?? string.Empty;
        var journey = ResolveJourney(path);
        if (journey is null)
        {
            await next(context);
            return;
        }

        var isBreakGlass = path.Contains("break-glass", StringComparison.OrdinalIgnoreCase);
        // Zero Trust 3.5 R1: the risk band of the session's sign-in (fail-open lookup, only for
        // journeys that declare maxRiskBand). Report mode records the outcome and refuses nothing.
        var riskGate = context.RequestServices?.GetService<RiskPolicyGate>();
        var risk = riskGate is null
            ? RiskGateContext.None
            : await riskGate.ResolveAsync(context, assurancePolicy.FindJourney(journey));
        var evaluation = assuranceBypassed
            ? assurancePolicy.EvaluateJourneyRisk(journey, risk.Band, risk.Mode, risk.StepUpCompleted, risk.PasskeyOverride)
            : assurancePolicy.EvaluateJourney(context.User, journey, isBreakGlass,
                risk.Band, risk.Mode, risk.StepUpCompleted, risk.PasskeyOverride);
        if (riskGate is not null)
            await riskGate.RecordAsync(context, evaluation, risk);
        if (!evaluation.Allowed)
        {
            // A risk refusal reuses the step-up contract of StepUpAuthenticationGuard
            // (errorCode step_up_required); the score and band are never sent to the caller.
            var riskAction = evaluation.Risk is { Enforced: true } enforced ? enforced.Action : null;
            var errorCode = riskAction switch
            {
                RiskPolicyActions.StepUp => "step_up_required",
                RiskPolicyActions.Deny => "risk_policy_denied",
                _ => "assurance_policy_denied"
            };
            if (riskAction == RiskPolicyActions.StepUp)
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordStepUpRequired("risk", evaluation.JourneyId);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            var problem = new ProblemDetails
            {
                Type = $"https://his-hope.com/errors/{errorCode}",
                Title = riskAction switch
                {
                    RiskPolicyActions.StepUp => "Step-up authentication required",
                    RiskPolicyActions.Deny => "Access denied",
                    _ => "Additional authentication required"
                },
                Status = StatusCodes.Status403Forbidden,
                Detail = riskAction switch
                {
                    RiskPolicyActions.StepUp => "A fresh MFA authentication is required for this action.",
                    RiskPolicyActions.Deny => "This action is not available for the current session. Sign in again with a passkey or contact a security administrator.",
                    _ => evaluation.Reason
                },
                Instance = context.Request.Path,
                Extensions =
                {
                    ["errorCode"] = errorCode,
                    ["journey"] = evaluation.JourneyId,
                    ["requiredAssurance"] = evaluation.RequiredAssurance,
                    ["reason"] = evaluation.Reason,
                    ["correlationId"] = HisHopeCorrelation.GetId(context),
                    ["traceId"] = context.TraceIdentifier
                }
            };
            await context.Response.WriteAsJsonAsync(
                problem, options: null, contentType: "application/problem+json",
                cancellationToken: context.RequestAborted);
            return;
        }

        await next(context);
    }

    public static string? ResolveJourney(string path)
    {
        // Break-glass routes live under /api/v1/admin/iam, so they must be matched
        // before the admin-write prefix: admin-write does not allow break-glass, and
        // every break-glass request was refused with "Break-glass not permitted for
        // journey". The break-glass journey still requires aal2 with MFA/passkey.
        if (path.Contains("break-glass", StringComparison.OrdinalIgnoreCase))
            return "break-glass";

        if (DbAccessConsoleSession.IsMatch(path))
            return null;

        if (path.StartsWith("/api/v1/admin/iam", StringComparison.OrdinalIgnoreCase) ||
            (path.StartsWith("/api/v1/admin", StringComparison.OrdinalIgnoreCase) &&
             !path.Contains("/me", StringComparison.OrdinalIgnoreCase)))
            return "admin-write";

        if (path.StartsWith("/api/v1/clinical", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/clinical/", StringComparison.OrdinalIgnoreCase))
            return "clinical-read";

        return null;
    }
}

public static class AssurancePolicyMiddlewareExtensions
{
    public static IApplicationBuilder UseAssurancePolicyEnforcement(this IApplicationBuilder app)
    {
        // Fail closed at startup outside development and tests: a policy file that does not
        // load (including an invalid maxRiskBand / highRiskAction) or an unknown
        // Security:RiskPolicy:Mode stops the host instead of surfacing on the first request.
        var environment = app.ApplicationServices.GetRequiredService<IHostEnvironment>();
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            _ = app.ApplicationServices.GetRequiredService<AssurancePolicyService>();
            var mode = app.ApplicationServices.GetRequiredService<IConfiguration>()[RiskPolicyOptions.ModeKey];
            if (!RiskPolicyOptions.IsValidMode(mode))
                throw new InvalidOperationException(
                    $"{RiskPolicyOptions.ModeKey} must be Off, Report or Enforce (found '{mode}').");
        }
        return app.UseMiddleware<AssurancePolicyMiddleware>();
    }
}
