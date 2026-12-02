using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace His.Hope.IdentityService.Api.Handlers;

/// <summary>
/// OAuth 2.0 Pushed Authorization Requests (RFC 9126) settings, section <c>Oidc:Par</c>:
/// <list type="bullet">
/// <item><c>Enabled</c> (default true): exposes <c>/connect/par</c> and advertises
/// <c>pushed_authorization_request_endpoint</c> in discovery. PAR is never required globally.</item>
/// <item><c>RequiredClients</c> (default empty): client ids that must use PAR; their plain
/// query-string authorize requests are refused. Read on every request, so a client can be
/// added or removed without a restart. The OpenIddict per-client requirement <c>ft:par</c>
/// on the application is honoured as well.</item>
/// <item><c>RequestUriLifetimeSeconds</c> (default 600, 30–3600): lifetime of a pushed
/// <c>request_uri</c>. It must cover the whole interactive sign-in (login, MFA, consent)
/// because the authorize URL keeps the same <c>request_uri</c> until a code is issued.</item>
/// </list>
/// </summary>
public static class OidcPushedAuthorizationPolicy
{
    public const string EnabledKey = "Oidc:Par:Enabled";
    public const string RequiredClientsSection = "Oidc:Par:RequiredClients";
    public const string RequestUriLifetimeSecondsKey = "Oidc:Par:RequestUriLifetimeSeconds";
    public const int DefaultRequestUriLifetimeSeconds = 600;

    public static bool IsEnabled(IConfiguration? configuration) =>
        configuration?.GetValue(EnabledKey, true) ?? true;

    public static TimeSpan ResolveRequestUriLifetime(IConfiguration? configuration)
    {
        var seconds = configuration?.GetValue(RequestUriLifetimeSecondsKey, DefaultRequestUriLifetimeSeconds)
            ?? DefaultRequestUriLifetimeSeconds;
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 30, 3600));
    }

    /// <summary>True when <paramref name="clientId"/> is listed in <c>Oidc:Par:RequiredClients</c> (exact match).</summary>
    public static bool IsRequiredFor(IConfiguration? configuration, string? clientId)
    {
        if (configuration is null || string.IsNullOrWhiteSpace(clientId))
            return false;

        return configuration.GetSection(RequiredClientsSection).GetChildren()
            .Any(entry => string.Equals(entry.Value?.Trim(), clientId, StringComparison.Ordinal));
    }

    public static bool IsPushedRequest(System.Security.Claims.ClaimsPrincipal? requestTokenPrincipal) =>
        string.Equals(
            requestTokenPrincipal?.GetClaim(OpenIddictConstants.Claims.Private.RequestTokenType),
            OpenIddictConstants.RequestTokenTypes.Private.PushedAuthorizationRequest,
            StringComparison.Ordinal);
}

/// <summary>
/// Replaces OpenIddict's <c>ValidatePushedEndpointPermissions</c>: a client may push an
/// authorization request when it holds <c>ept:pushed_authorization</c> or the authorization
/// endpoint permission <c>ept:authorization</c>. PAR only changes how the same authorization
/// request reaches this server, so every client allowed to authorize may use it without a
/// change to its stored permissions. All other PAR checks (client authentication, redirect URI,
/// response type, scope, grant type permissions, PKCE) stay OpenIddict's own.
/// </summary>
public sealed class PushedAuthorizationEndpointPermissionHandler(
    IOpenIddictApplicationManager applicationManager,
    ILogger<PushedAuthorizationEndpointPermissionHandler> logger)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidatePushedAuthorizationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ValidatePushedAuthorizationRequestContext>()
            .AddFilter<OpenIddictServerHandlerFilters.RequireEndpointPermissionsEnabled>()
            .AddFilter<OpenIddictServerHandlerFilters.RequireDegradedModeDisabled>()
            .UseScopedHandler<PushedAuthorizationEndpointPermissionHandler>()
            .SetOrder(OpenIddictServerHandlers.Authentication.ValidatePushedEndpointPermissions.Descriptor.Order)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public async ValueTask HandleAsync(OpenIddictServerEvents.ValidatePushedAuthorizationRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var application = string.IsNullOrEmpty(context.ClientId)
            ? null
            : await applicationManager.FindByClientIdAsync(context.ClientId);
        if (application is not null &&
            (await applicationManager.HasPermissionAsync(application, OpenIddictConstants.Permissions.Endpoints.PushedAuthorization) ||
             await applicationManager.HasPermissionAsync(application, OpenIddictConstants.Permissions.Endpoints.Authorization)))
            return;

        logger.LogInformation("Pushed authorization request refused: client {ClientId} may not use the authorization endpoint.",
            context.ClientId);
        context.Reject(
            error: OpenIddictConstants.Errors.UnauthorizedClient,
            description: "This client application is not allowed to use the pushed authorization endpoint.");
    }
}

/// <summary>
/// Refuses authorize requests that did not come through PAR for clients listed in
/// <c>Oidc:Par:RequiredClients</c>. Runs right after OpenIddict's own per-client
/// <c>ft:par</c> requirement check and fails the same way: OpenIddict answers authorize
/// validation errors with a 400 error response, not a redirect to the client.
/// </summary>
public sealed class RequirePushedAuthorizationForListedClientsHandler(
    IConfiguration configuration,
    ILogger<RequirePushedAuthorizationForListedClientsHandler> logger)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ValidateAuthorizationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ValidateAuthorizationRequestContext>()
            .UseSingletonHandler<RequirePushedAuthorizationForListedClientsHandler>()
            .SetOrder(OpenIddictServerHandlers.Authentication.ValidatePushedAuthorizationRequestsRequirement.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ValidateAuthorizationRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!OidcPushedAuthorizationPolicy.IsRequiredFor(configuration, context.ClientId) ||
            OidcPushedAuthorizationPolicy.IsPushedRequest(context.RequestTokenPrincipal))
            return default;

        logger.LogInformation("Authorization request refused: client {ClientId} must use pushed authorization requests.",
            context.ClientId);
        context.Reject(
            error: OpenIddictConstants.Errors.InvalidRequest,
            description: "This client must use pushed authorization requests: send the request to the pushed authorization endpoint and use the returned request_uri.");
        return default;
    }
}
