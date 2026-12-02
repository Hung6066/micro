using System.Security.Claims;
using System.Globalization;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.Services;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.IdentityService.Application.OpenShip;
using His.Hope.IdentityService.Application.Security;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.SharedKernel.Authorization;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using OpenIddictEntityFrameworkCore = OpenIddict.EntityFrameworkCore.Models;

namespace His.Hope.IdentityService.Api.Endpoints;

public static class IdentityOidcAuthorizeEndpoints
{
    /// <summary>Configuration list of <see cref="ClientMaxAuthAgePolicy"/> entries.</summary>
    public const string ClientMaxAuthAgeSection = "Security:ClientMaxAuthAge";

    private const int DefaultClientMaxAuthAgeMinutes = 60;

    /// <summary>
    /// Tier 2 sign-in policy of a privileged OIDC client (Warpgate, Vault): the interactive
    /// sign-in behind the IdentityService cookie must be at most <paramref name="MaxAuthAgeMinutes"/>
    /// old and, with <paramref name="RequireMfa"/>, must have completed a second factor.
    /// Enforced at /connect/authorize whether or not the client sends max_age.
    /// </summary>
    public sealed record ClientMaxAuthAgePolicy(string ClientId, int MaxAuthAgeMinutes, bool RequireMfa);

    /// <summary>
    /// Reads <c>Security:ClientMaxAuthAge</c>: a list of <c>{ ClientId, MaxAuthAgeMinutes, RequireMfa }</c>.
    /// A missing or invalid age falls back to 60 minutes and RequireMfa defaults to true, so a
    /// half-written entry is never weaker than the intended policy.
    /// </summary>
    public static ClientMaxAuthAgePolicy? ResolveClientMaxAuthAgePolicy(IConfiguration? configuration, string? clientId)
    {
        if (configuration is null || string.IsNullOrWhiteSpace(clientId))
            return null;

        foreach (var entry in configuration.GetSection(ClientMaxAuthAgeSection).GetChildren())
        {
            if (!string.Equals(entry["ClientId"], clientId, StringComparison.Ordinal))
                continue;
            var minutes = int.TryParse(entry["MaxAuthAgeMinutes"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value is >= 1 and <= 1440
                ? value
                : DefaultClientMaxAuthAgeMinutes;
            var requireMfa = !bool.TryParse(entry["RequireMfa"], out var mfa) || mfa;
            return new ClientMaxAuthAgePolicy(clientId, minutes, requireMfa);
        }

        return null;
    }

    /// <summary>
    /// True when the cookie principal does not satisfy the client's Tier 2 policy: its
    /// <c>auth_time</c> is missing or older than the allowed age, or MFA is required and its
    /// <c>amr</c> has no second factor.
    /// </summary>
    public static bool RequiresClientReauthentication(
        ClaimsPrincipal principal,
        ClientMaxAuthAgePolicy? policy,
        DateTimeOffset? now = null) =>
        policy is not null &&
        (policy.RequireMfa && !HasCompletedMfa(principal) ||
         !IsAuthenticatedWithin(principal, TimeSpan.FromMinutes(policy.MaxAuthAgeMinutes), now));

    public static bool HasFreshAuthentication(
        ClaimsPrincipal principal,
        long maxAgeSeconds,
        DateTimeOffset? now = null)
    {
        if (maxAgeSeconds is < 1 or > 300)
            return false;

        return IsAuthenticatedWithin(principal, TimeSpan.FromSeconds(maxAgeSeconds), now);
    }

    private static bool IsAuthenticatedWithin(ClaimsPrincipal principal, TimeSpan window, DateTimeOffset? now)
    {
        var value = principal.FindFirst("auth_time")?.Value;
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds))
            return false;

        DateTimeOffset authenticatedAt;
        try
        {
            authenticatedAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
        var age = (now ?? DateTimeOffset.UtcNow) - authenticatedAt;
        return age >= TimeSpan.FromSeconds(-30) && age <= window;
    }

    public static bool RequiresFreshAuthentication(
        ClaimsPrincipal principal,
        long? requestedMaxAgeSeconds,
        bool promptLogin,
        DateTimeOffset? now = null)
    {
        if (requestedMaxAgeSeconds == 0)
            return true;

        // Enforce at most five minutes even when a client asks for a longer
        // max_age. A stricter issuer policy is safe and avoids stale MFA reuse.
        var freshnessWindowSeconds = requestedMaxAgeSeconds.HasValue
            ? Math.Clamp(requestedMaxAgeSeconds.Value, 1L, 300L)
            : 300L;
        var authenticationIsFresh = HasFreshAuthentication(principal, freshnessWindowSeconds, now);
        return requestedMaxAgeSeconds.HasValue && !authenticationIsFresh || promptLogin && !authenticationIsFresh;
    }

    public static IReadOnlyList<string> ResolveClaimDestinations(string claimType) => claimType switch
    {
        // Downstream relying parties need these claims from the ID token to
        // enforce step-up and freshness at the time of the OIDC login.
        "amr" or "auth_time" =>
        [OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken],
        // Identity claims go to access + identity token.
        "name" or "given_name" or "family_name" or "email" or "email_verified" =>
        [OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken],
        // OpenShip console roles. Only issued to configured console clients;
        // relying parties such as Headscale/Grafana read them from the ID token.
        OpenShipConsoleClaims.Groups =>
        [OpenIddictConstants.Destinations.AccessToken, OpenIddictConstants.Destinations.IdentityToken],
        // Role claim goes to access token only.
        "role" or ClaimTypes.Role => [OpenIddictConstants.Destinations.AccessToken],
        _ => [OpenIddictConstants.Destinations.AccessToken]
    };

    /// <summary>
    /// Emits exactly one <c>email_verified</c> claim for the <c>email</c> scope.
    /// The standard <c>email</c> claim is added once at token issuance by the
    /// OpenIddict sign-in handler; adding it here as well produced two values,
    /// serialized as a JSON array, which relying parties (Headscale) reject.
    /// </summary>
    public static void AddEmailScopeClaims(ClaimsIdentity identity, string? email, bool emailConfirmed)
    {
        ArgumentNullException.ThrowIfNull(identity);
        foreach (var existing in identity.FindAll(OpenIddictConstants.Claims.EmailVerified).ToArray())
            identity.RemoveClaim(existing);

        if (string.IsNullOrWhiteSpace(email))
            return;

        identity.AddClaim(new Claim(
            OpenIddictConstants.Claims.EmailVerified,
            emailConfirmed ? "true" : "false",
            ClaimValueTypes.Boolean));
    }

    public static void MapIdentityOidcAuthorizeEndpoints(this WebApplication app)
    {
        app.MapGet(IdentityApiRoutes.OidcAuthorize, async (
            HttpContext context,
            SignInManager<User> signInManager,
            UserManager<User> userManager,
            IOpenIddictScopeManager scopeManager,
            IdentityDbContext db,
            OidcLoginCompletionService completion,
            IOpenShipConsoleAccessResolver consoleAccess,
            IOptions<OpenShipConsoleOptions> consoleOptions,
            IConfiguration configuration,
            ILoggerFactory loggerFactory) =>
        {
            // Access the OpenIddict server transaction to get the validated request. For a pushed
            // authorization request (RFC 9126) OpenIddict has already replaced it with the pushed
            // parameters, and the query string holds only client_id and request_uri. The redirects
            // below (login, MFA, consent, Tier 2) return to that same URL, and the request_uri stays
            // valid until the code is issued (OpenIddict redeems the request token at sign-in).
            var feature = context.Features.Get<OpenIddictServerAspNetCoreFeature>();
            var request = feature?.Transaction?.Request
                ?? throw new InvalidOperationException("OpenIddict request not found.");

            // User must be authenticated (cookie from earlier login)
            if (context.User.Identity is not { IsAuthenticated: true })
            {
                return Results.Challenge(new AuthenticationProperties
                {
                    RedirectUri = context.Request.Path + context.Request.QueryString
                }, new[] { IdentityConstants.ApplicationScheme });
            }

            var user = await userManager.GetUserAsync(context.User)
                ?? throw new InvalidOperationException("Authenticated user not found.");

            // A valid application cookie is not proof that the current OIDC
            // authorization transaction completed MFA. Re-enter the shared MFA gate
            // unless the cookie carries a verified second-factor amr claim.
            var mfaEnabled = user.TwoFactorEnabled || await db.UserMfas
                .AsNoTracking()
                .AnyAsync(item => item.UserId == user.Id && item.IsEnabled, context.RequestAborted);

            // Tier 2: a privileged client (Security:ClientMaxAuthAge, e.g. Warpgate and Vault)
            // re-authenticates when the sign-in behind the cookie is older than its limit or has no
            // second factor, even without max_age. Like prompt=login, but the cookie is signed out
            // so /Account/Login asks for the password and then MFA. The return URL is the full
            // authorize request (PKCE, state and nonce survive) and the fresh sign-in satisfies
            // the policy, so this cannot loop. A stricter max_age from the client still applies below.
            var clientPolicy = ResolveClientMaxAuthAgePolicy(configuration, request.ClientId);
            if (RequiresClientReauthentication(context.User, clientPolicy))
            {
                var logger = loggerFactory.CreateLogger(typeof(IdentityOidcAuthorizeEndpoints));
                if (clientPolicy!.RequireMfa && !mfaEnabled)
                {
                    // Signing in again could never produce MFA; refuse instead of looping.
                    logger.LogWarning("Client {ClientId} requires MFA but {UserId} has no MFA enrolled; authorization refused.",
                        request.ClientId, user.Id);
                    return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
                }

                logger.LogInformation("Client {ClientId} requires a sign-in within {Minutes} minutes{Mfa}; {UserId} is asked to sign in again.",
                    request.ClientId, clientPolicy.MaxAuthAgeMinutes, clientPolicy.RequireMfa ? " with MFA" : string.Empty, user.Id);
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordClientReauth(clientPolicy.ClientId);
                await signInManager.SignOutAsync();
                return Results.Redirect(
                    $"/Account/Login?returnUrl={Uri.EscapeDataString(context.Request.Path + context.Request.QueryString)}");
            }

            var requiresFreshAuthentication = RequiresFreshAuthentication(
                context.User,
                request.MaxAge,
                request.HasPromptValue(OpenIddictConstants.PromptValues.Login));
            if (requiresFreshAuthentication && !mfaEnabled)
            {
                // Never turn a max_age/prompt=login request into a fresh
                // password-only identity when MFA is not enrolled.
                return Results.Forbid(authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            if (mfaEnabled && (!HasCompletedMfa(context.User) || requiresFreshAuthentication))
            {
                var authorizeReturnUrl = context.Request.Path + context.Request.QueryString;
                var authenticationMethods = context.User.FindAll(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod)
                    .Select(claim => claim.Value)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (authenticationMethods.Length == 0)
                    authenticationMethods = ["pwd"];

                var mfa = await completion.CompletePrimaryAsync(
                    context,
                    user,
                    authorizeReturnUrl,
                    authenticationMethods,
                    context.RequestAborted);
                return Results.Redirect(mfa.RedirectUrl);
            }

            var requestedScopes = request.GetScopes().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingConsent = await db.ClientConsents
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.UserId == user.Id && c.ClientId == request.ClientId && c.IsActive, context.RequestAborted);
            var grantedScopes = existingConsent is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : ParseConsentScopes(existingConsent.Scopes);

            if (!requestedScopes.IsSubsetOf(grantedScopes))
            {
                var consentReturnUrl = context.Request.Path + context.Request.QueryString;
                return Results.Redirect($"/Account/Consent?returnUrl={Uri.EscapeDataString(consentReturnUrl)}");
            }

            var principal = await signInManager.CreateUserPrincipalAsync(user);

            if (request.HasScope(OpenIddictConstants.Scopes.Email) && principal.Identity is ClaimsIdentity emailIdentity)
            {
                AddEmailScopeClaims(emailIdentity, user.Email, user.EmailConfirmed);
            }

            // Ensure sub claim is set (OpenIddict requires it on the principal directly)
            principal.SetClaim(OpenIddictConstants.Claims.Subject, user.Id.ToString());
            principal.SetClaim(AuthorizationConstants.Claims.PrincipalType, AuthorizationConstants.PrincipalTypes.Human);

            // Carry the interactive authentication time into the OIDC principal
            // so downstream assurance policies can enforce fresh step-up MFA.
            var authenticationTime = context.User.FindFirst("auth_time")?.Value;
            if (long.TryParse(authenticationTime, out var authenticationTimeValue))
            {
                principal.SetClaim("auth_time", authenticationTimeValue);
            }

            // Zero Trust 2.2 / 2.3: carry the sign-in decisions of OidcLoginCompletionService
            // (privileged account, fresh device posture) into the tokens.
            foreach (var zeroTrustClaim in new[]
                     {
                         His.Hope.IdentityService.Application.DevicePosture.ZeroTrustClaims.PrivilegedAccount,
                         His.Hope.IdentityService.Application.DevicePosture.ZeroTrustClaims.DevicePostureFresh
                     })
            {
                if (string.Equals(context.User.FindFirst(zeroTrustClaim)?.Value, "true", StringComparison.OrdinalIgnoreCase))
                    principal.SetClaim(zeroTrustClaim, "true");
            }

            // The known device of the sign-in goes into the access token (and, through the
            // stored principal, every refreshed one): a remote sign-out of that device then
            // refuses its tokens before expiry and its refresh tokens at the token endpoint.
            if (His.Hope.IdentityService.Api.KnownDevices.KnownDeviceSessions.ReadDeviceClaim(context.User) is { } knownDeviceId)
                principal.SetClaim(His.Hope.IdentityService.Application.KnownDevices.UnfamiliarDevicePolicy.DeviceClaim, knownDeviceId.ToString());

            // Preserve the authentication methods completed in the interactive
            // cookie. CreateUserPrincipalAsync builds a fresh principal from the
            // user record and otherwise drops amr=otp/passkey, causing Angular/mobile
            // MFA status checks to reject a session that already passed MFA.
                var completedAuthenticationMethods = context.User.FindAll(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod)
                .Select(claim => claim.Value)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (principal.Identity is ClaimsIdentity principalIdentity)
            {
                foreach (var method in completedAuthenticationMethods)
                {
                    if (!principalIdentity.FindAll(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod).Any(claim =>
                            string.Equals(claim.Value, method, StringComparison.OrdinalIgnoreCase)))
                    {
                        principalIdentity.AddClaim(new Claim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod, method));
                    }
                }

                // Keep the verified second factor explicit and scalar in the OIDC
                // token. This avoids claim serializers collapsing multiple amr values
                // into a shape that the Angular/mobile status endpoint cannot read.
                var verifiedSecondFactor = completedAuthenticationMethods.FirstOrDefault(
                    method => string.Equals(method, "passkey", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(method, "otp", StringComparison.OrdinalIgnoreCase));
                if (verifiedSecondFactor is not null)
                    principal.SetClaim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod, verifiedSecondFactor);
            }

            principal.SetScopes(request.GetScopes());

            // Permissions are derived from the persisted roles at authorization time
            // so every newly issued access token carries the same policy data used by
            // the admin APIs. This is intentionally done before SignIn: token-request
            // handlers are not guaranteed to run for every authorization-code flow.
            var roleNames = (await userManager.GetRolesAsync(user))
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (principal.Identity is ClaimsIdentity roleIdentity)
            {
                foreach (var roleName in roleNames)
                {
                    if (!roleIdentity.FindAll(OpenIddictConstants.Claims.Role)
                        .Any(claim => string.Equals(claim.Value, roleName, StringComparison.OrdinalIgnoreCase)))
                    {
                        roleIdentity.AddClaim(new Claim(OpenIddictConstants.Claims.Role, roleName));
                    }
                }
            }
            var permissions = await db.RolePermissions
                .Where(rolePermission => roleNames.Contains(rolePermission.Role.Name!))
                .Select(rolePermission => rolePermission.PermissionCode)
                .Distinct()
                .ToListAsync(context.RequestAborted);
            permissions.AddRange(await db.BreakGlassRequests
                .Where(request => request.SubjectUserId == user.Id && request.Status == "approved" && request.RevokedAt == null && request.ExpiresAt > DateTime.UtcNow)
                .Select(request => request.PermissionCode)
                .ToListAsync(context.RequestAborted));
            permissions = permissions.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (permissions.Count > 0)
                principal.SetClaim(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.Permissions, string.Join(",", permissions));

            // OpenShip console roles come from IAM groups and are only issued to
            // the configured console clients. The token endpoint recomputes them
            // on code redemption and refresh (CustomPopulateTokenClaims).
            if (principal.Identity is ClaimsIdentity groupsIdentity)
            {
                foreach (var existing in groupsIdentity.FindAll(OpenShipConsoleClaims.Groups).ToArray())
                    groupsIdentity.RemoveClaim(existing);
                if (consoleOptions.Value.IsConsoleClient(request.ClientId))
                {
                    var access = await consoleAccess.ResolveAsync(user.Id, context.RequestAborted);
                    foreach (var group in access.Groups)
                        groupsIdentity.AddClaim(new Claim(OpenShipConsoleClaims.Groups, group));
                }
            }

            var resources = new List<string>();
            await foreach (var resource in scopeManager.ListResourcesAsync(principal.GetScopes()))
                resources.Add(resource);
            principal.SetResources(resources);

            // Set claim destinations: required for OpenIddict to accept the principal
            foreach (var claim in principal.Claims)
            {
                claim.SetDestinations(ResolveClaimDestinations(claim.Type));
            }

            return Results.SignIn(principal,
                properties: new AuthenticationProperties { RedirectUri = request.RedirectUri },
                authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        // ─── OIDC Consent Page ───────────────────────────────────────────────
        // The authorization request has already been validated by OpenIddict when
        // this page is reached. The protected request token prevents form tampering
        // with redirect_uri, client_id, or scopes while the user is deciding.
    }

    private static HashSet<string> ParseConsentScopes(string scopesJson) =>
        new(JsonSerializer.Deserialize<List<string>>(scopesJson) ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

    private static bool HasCompletedMfa(ClaimsPrincipal principal) =>
        principal.Claims
            .Where(claim => claim.Type is His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Claims.AuthenticationMethod
                or ClaimTypes.AuthenticationMethod
                or "http://schemas.microsoft.com/claims/authnmethodsreferences")
            .SelectMany(claim => claim.Value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(value =>
                string.Equals(value.Trim('"'), "otp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value.Trim('"'), "passkey", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value.Trim('"'), "recovery_code", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value.Trim('"'), "device_approval", StringComparison.OrdinalIgnoreCase));
}
