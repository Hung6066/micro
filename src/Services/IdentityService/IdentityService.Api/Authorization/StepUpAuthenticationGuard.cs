using System.Security.Claims;
using His.Hope.IdentityService.Application.Assurance;
using Microsoft.AspNetCore.Http;

namespace His.Hope.IdentityService.Api.Authorization;

/// <summary>
/// Shared guard for operations that change access or cross a tenant boundary.
/// A role alone is not sufficient: the current session must carry an MFA-capable
/// authentication method and a recent authentication timestamp.
/// </summary>
public static class StepUpAuthenticationGuard
{
    public const int DefaultMaxAgeMinutes = 15;

    /// <summary>
    /// The amr values that count as a second factor for step-up: otp/totp/mfa and
    /// passkey/webauthn (through <see cref="AssuranceClaimResolver"/>), hwk (hardware-bound key,
    /// RFC 8176) and device_approval (number matching on a trusted device; that sign-in also
    /// carries amr=mfa, and it is never offered to privileged accounts under the enforced
    /// passkey policy). A recovery code alone does not count, nor does a password.
    /// </summary>
    public static bool HasMfa(ClaimsPrincipal principal) =>
        AssuranceClaimResolver.ResolveFactors(principal)
            .Any(factor => factor is "mfa" or "passkey") ||
        principal.FindAll(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod)
            .Any(claim => string.Equals(claim.Value, "hwk", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(claim.Value, "device_approval", StringComparison.OrdinalIgnoreCase));

    public static bool HasFreshMfa(
        ClaimsPrincipal principal,
        int maxAgeMinutes = DefaultMaxAgeMinutes) =>
        HasMfa(principal) && AssuranceClaimResolver.HasFreshAuthentication(principal, maxAgeMinutes);

    /// <summary>
    /// Zero Trust 2.2: when the privileged-passkey policy is enforced, the step-up of a
    /// super admin or of another privileged account (claim privileged_account=true, issued
    /// at sign-in for openship-ops-* members) must come from a passkey; a one-time code is
    /// not enough.
    /// </summary>
    private static bool RequiresPasskey(HttpContext http) =>
        IsPrivilegedPrincipal(http.User) &&
        PrivilegedPasskeyPolicy.ResolveMode(http.RequestServices?.GetService<IConfiguration>()) == PrivilegedPasskeyMode.Enforce &&
        !AssuranceClaimResolver.ResolveFactors(http.User).Contains("passkey");

    internal static bool IsPrivilegedPrincipal(ClaimsPrincipal principal) =>
        string.Equals(principal.FindFirst(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.SuperAdmin)?.Value, "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(principal.FindFirst(His.Hope.IdentityService.Application.DevicePosture.ZeroTrustClaims.PrivilegedAccount)?.Value, "true", StringComparison.OrdinalIgnoreCase);

    public static IResult? RequireFreshMfa(
        HttpContext http,
        int maxAgeMinutes = DefaultMaxAgeMinutes)
    {
        var refusal = Evaluate(http, maxAgeMinutes);
        if (refusal is not null)
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordStepUpRequired(
                HasFreshMfa(http.User, maxAgeMinutes) ? "passkey_required" : "stale_mfa",
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.JourneyOf(http));
        return refusal;
    }

    private static IResult? Evaluate(HttpContext http, int maxAgeMinutes) =>
        HasFreshMfa(http.User, maxAgeMinutes) && RequiresPasskey(http)
            ? Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Passkey step-up required",
                detail: "This action requires signing in with a passkey.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "passkey_step_up_required" })
            : HasFreshMfa(http.User, maxAgeMinutes)
            ? null
            : Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Step-up authentication required",
                detail: $"A fresh MFA authentication within {maxAgeMinutes} minutes is required.",
                extensions: new Dictionary<string, object?> { ["errorCode"] = "step_up_required" });

    /// <summary>
    /// Protects administrative mutation groups while leaving read endpoints
    /// available without repeating the step-up challenge.
    /// </summary>
    public static async ValueTask<object?> RequireFreshMfaForMutationFilter(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var isMutation = HttpMethods.IsPost(context.HttpContext.Request.Method) ||
                         HttpMethods.IsPut(context.HttpContext.Request.Method) ||
                         HttpMethods.IsPatch(context.HttpContext.Request.Method) ||
                         HttpMethods.IsDelete(context.HttpContext.Request.Method);
        var isReadOnlyPost = HttpMethods.IsPost(context.HttpContext.Request.Method) &&
                             IsReadOnlyPost(context.HttpContext.Request.Path);

        if (isMutation && !isReadOnlyPost)
        {
            if (RequireFreshMfa(context.HttpContext) is { } failure)
                return failure;
        }

        return await next(context);
    }

    private static bool IsReadOnlyPost(PathString path)
    {
        var value = path.Value ?? string.Empty;
        return value.EndsWith("/policies/lint", StringComparison.OrdinalIgnoreCase) ||
               value.EndsWith("/policies/compile", StringComparison.OrdinalIgnoreCase) ||
               value.EndsWith("/analyzer", StringComparison.OrdinalIgnoreCase) ||
               value.EndsWith("/analyzer/new-access-diff", StringComparison.OrdinalIgnoreCase);
    }
}
