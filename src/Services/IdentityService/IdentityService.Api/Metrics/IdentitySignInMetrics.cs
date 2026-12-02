using System.Diagnostics.Metrics;
using His.Hope.IdentityService.Api.Endpoints;
using Microsoft.AspNetCore.WebUtilities;

namespace His.Hope.IdentityService.Api.Metrics;

/// <summary>
/// Interactive sign-in, second-factor, device and access-lifecycle counters on the identity meter
/// (His.Hope.Identity, on the OpenTelemetry allow-list). Every name starts with <c>identity_</c>
/// (the Prometheus job keeps only identity_.* and audit_.*) and already ends in <c>_total</c>, so
/// the exporter publishes it unchanged. Labels are small fixed vocabularies: every value passes
/// through <see cref="Label"/> or a mapping below, and no user id, e-mail or IP is ever a label.
/// </summary>
public static class IdentitySignInMetrics
{
    public const string MeterName = "His.Hope.Identity";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    public static readonly Counter<long> SignInCompleted = Meter.CreateCounter<long>(
        "identity_signin_completed_total", description: "Completed interactive sign-ins by primary method, second factor and client tier");
    public static readonly Counter<long> SignInFailed = Meter.CreateCounter<long>(
        "identity_signin_failed_total", description: "Refused interactive sign-in attempts by stage and reason");
    public static readonly Counter<long> MfaChallenge = Meter.CreateCounter<long>(
        "identity_mfa_challenge_total", description: "Pending second-factor challenges created, by preferred method and device familiarity");
    public static readonly Counter<long> DeviceApproval = Meter.CreateCounter<long>(
        "identity_device_approval_total", description: "Number-matching sign-in approvals by outcome");
    public static readonly Counter<long> KnownDevice = Meter.CreateCounter<long>(
        "identity_known_device_total", description: "Known-device registry events");
    public static readonly Counter<long> NewDeviceNotification = Meter.CreateCounter<long>(
        "identity_new_device_notification_total", description: "New-device sign-in notifications by channel and outcome");
    public static readonly Counter<long> StepUpRequired = Meter.CreateCounter<long>(
        "identity_step_up_required_total", description: "Requests refused for a missing fresh second factor, by reason and journey");
    public static readonly Counter<long> ClientReauth = Meter.CreateCounter<long>(
        "identity_client_reauth_total", description: "Tier 2 re-authentications forced at /connect/authorize by client");
    public static readonly Counter<long> RiskDecision = Meter.CreateCounter<long>(
        "identity_risk_decision_total", description: "Risk policy decisions on journeys that declare a maximum risk band");
    public static readonly Counter<long> AccessGrantExpired = Meter.CreateCounter<long>(
        "identity_access_grant_expired_total", description: "Time-bound access request grants closed by the expiry sweep");
    public static readonly Counter<long> AccessGrantRevoked = Meter.CreateCounter<long>(
        "identity_access_grant_revoked_total", description: "Access request grants whose roles were taken back, by source");
    public static readonly Counter<long> DbAccessGrant = Meter.CreateCounter<long>(
        "identity_db_access_grant_total", description: "Database access grant lifecycle by level and decision");

    // ─── recording ───

    public static void RecordSignInCompleted(IEnumerable<string> primaryMethods, string? secondFactor, string clientTier) =>
        SignInCompleted.Add(1,
            Tag("method", PrimaryMethod(primaryMethods)),
            Tag("mfa", SecondFactor(secondFactor)),
            Tag("client_tier", clientTier));

    public static void RecordSignInFailed(string stage, string reason) =>
        SignInFailed.Add(1, Tag("stage", Label(stage)), Tag("reason", Label(reason)));

    public static void RecordMfaChallenge(string? preferred, bool unfamiliarDevice) =>
        MfaChallenge.Add(1, Tag("preferred", Label(preferred ?? "none")), Tag("unfamiliar_device", unfamiliarDevice ? "true" : "false"));

    public static void RecordDeviceApproval(string outcome) =>
        DeviceApproval.Add(1, Tag("outcome", Label(outcome)));

    /// <summary>Counts the outcome and returns <paramref name="result"/> unchanged (for one-line refusals).</summary>
    public static T CountDeviceApproval<T>(string outcome, T result)
    {
        RecordDeviceApproval(outcome);
        return result;
    }

    public static void RecordKnownDevice(string @event) =>
        KnownDevice.Add(1, Tag("event", Label(@event)));

    public static void RecordNewDeviceNotification(string channel, string outcome) =>
        NewDeviceNotification.Add(1, Tag("channel", Label(channel)), Tag("outcome", Label(outcome)));

    public static void RecordStepUpRequired(string reason, string journey) =>
        StepUpRequired.Add(1, Tag("reason", Label(reason)), Tag("journey", Journey(journey)));

    public static void RecordClientReauth(string clientId) =>
        ClientReauth.Add(1, Tag("client_id", Label(clientId, maxLength: 64)));

    public static void RecordRiskDecision(string journey, string band, string decision, string mode) =>
        RiskDecision.Add(1, new System.Diagnostics.TagList
        {
            Tag("journey", Label(journey)), Tag("band", Label(band)), Tag("decision", Label(decision)), Tag("mode", Label(mode))
        });

    public static void RecordAccessGrantExpired() => AccessGrantExpired.Add(1);

    public static void RecordAccessGrantRevoked(string source) =>
        AccessGrantRevoked.Add(1, Tag("source", Label(source)));

    public static void RecordDbAccessGrant(string? level, string decision, long count = 1)
    {
        if (count > 0)
            DbAccessGrant.Add(count, Tag("level", Label(level ?? "unknown")), Tag("decision", Label(decision)));
    }

    // ─── label helpers ───

    /// <summary>
    /// Primary method of a sign-in from its amr values: password, passkey, ldap, saml, mtls,
    /// otherwise external (a federated provider such as Google or Microsoft).
    /// </summary>
    public static string PrimaryMethod(IEnumerable<string> methods)
    {
        var values = methods.Select(value => value.Trim().ToLowerInvariant()).ToArray();
        if (values.Contains("passkey") || values.Contains("webauthn")) return "passkey";
        if (values.Contains("pwd")) return "password";
        if (values.Contains("ldap")) return "ldap";
        if (values.Contains("saml")) return "saml";
        if (values.Contains("mtls")) return "mtls";
        return values.Length == 0 ? "unknown" : "external";
    }

    public static string SecondFactor(string? method) => method?.Trim().ToLowerInvariant() switch
    {
        null or "" => "none",
        "otp" or "totp" => "otp",
        "passkey" or "webauthn" => "passkey",
        "recovery_code" => "recovery_code",
        "device_approval" => "device_approval",
        "mobile_approval" => "mobile_approval",
        _ => "other"
    };

    /// <summary>
    /// default, or tier2 when the sign-in returns to /connect/authorize of a client with a
    /// Security:ClientMaxAuthAge policy (Warpgate, Vault).
    /// </summary>
    public static string ClientTier(IConfiguration? configuration, string? returnUrl)
    {
        if (configuration is null || string.IsNullOrWhiteSpace(returnUrl))
            return "default";
        var queryStart = returnUrl.IndexOf('?');
        var path = queryStart < 0 ? returnUrl : returnUrl[..queryStart];
        if (queryStart < 0 || !path.EndsWith(His.Hope.Contracts.Identity.IdentityApiRoutes.OidcAuthorize, StringComparison.Ordinal))
            return "default";
        var query = QueryHelpers.ParseQuery(returnUrl[queryStart..]);
        return query.TryGetValue("client_id", out var clientId) &&
               IdentityOidcAuthorizeEndpoints.ResolveClientMaxAuthAgePolicy(configuration, clientId.ToString()) is not null
            ? "tier2"
            : "default";
    }

    /// <summary>The route template of the endpoint (a fixed set), or the first path segments.</summary>
    public static string JourneyOf(HttpContext? context)
    {
        if (context?.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { Length: > 0 } template })
            return template;
        return "unknown";
    }

    /// <summary>Lower-case, [a-z0-9_.:/{}-] only, bounded, so a label value can never carry free text.</summary>
    public static string Label(string? value, int maxLength = 48)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "unknown";
        var chars = value.Trim().ToLowerInvariant()
            .Select(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or ':' or '/' or '{' or '}' ? character : '_')
            .Take(maxLength)
            .ToArray();
        return new string(chars);
    }

    private static string Journey(string journey) => Label(journey, maxLength: 96);

    private static KeyValuePair<string, object?> Tag(string key, string value) => new(key, value);
}
