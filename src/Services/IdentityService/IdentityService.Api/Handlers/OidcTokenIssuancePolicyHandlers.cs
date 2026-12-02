using His.Hope.IdentityService.Api.Configuration;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace His.Hope.IdentityService.Api.Handlers;

/// <summary>
/// Per-client signing algorithm overrides (<c>Oidc:Signing:ClientAlgorithms</c>): a list of
/// <c>{ ClientId, Algorithm }</c> where Algorithm is RS256 or ES256. Clients not listed use
/// <c>Oidc:Signing:PreferredAlgorithm</c> (RS256 by default). Read on every token so an
/// override can be added or removed without a restart.
/// </summary>
public static class OidcSigningAlgorithmPolicy
{
    public const string ClientAlgorithmsSection = "Oidc:Signing:ClientAlgorithms";

    /// <summary>The override for <paramref name="clientId"/>, or null when the client is not listed.</summary>
    public static string? ResolveClientOverride(IConfiguration? configuration, string? clientId)
    {
        if (configuration is null || string.IsNullOrWhiteSpace(clientId))
            return null;

        foreach (var entry in configuration.GetSection(ClientAlgorithmsSection).GetChildren())
        {
            if (!string.Equals(entry["ClientId"], clientId, StringComparison.Ordinal))
                continue;
            // A typo must not silently fall back: an unknown value keeps the default
            // signing key and is reported by the handler's log line.
            return OidcSecurityConfiguration.NormalizeSigningAlgorithm(entry["Algorithm"]) is { } algorithm
                && !string.IsNullOrWhiteSpace(entry["Algorithm"])
                ? algorithm
                : null;
        }

        return null;
    }

    /// <summary>
    /// The first registered credentials for <paramref name="algorithm"/> (the active key of
    /// that algorithm, because additional keys are registered after it), or null.
    /// </summary>
    public static SigningCredentials? FindCredentials(IEnumerable<SigningCredentials> credentials, string algorithm)
        => credentials.FirstOrDefault(candidate =>
            candidate.Key is AsymmetricSecurityKey &&
            string.Equals(candidate.Algorithm, algorithm, StringComparison.Ordinal));
}

/// <summary>
/// Applies <see cref="OidcSigningAlgorithmPolicy"/> to access and identity tokens. Runs right
/// after OpenIddict attached its default credentials (the first registered key). Other token
/// types (codes, refresh tokens) are only read back by this server and keep the default.
/// </summary>
public sealed class ClientSigningAlgorithmHandler(
    IConfiguration configuration,
    ILogger<ClientSigningAlgorithmHandler> logger)
    : IOpenIddictServerHandler<OpenIddictServerEvents.GenerateTokenContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.GenerateTokenContext>()
            .UseSingletonHandler<ClientSigningAlgorithmHandler>()
            .SetOrder(OpenIddictServerHandlers.Protection.AttachSecurityCredentials.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.GenerateTokenContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.TokenType is not (OpenIddictConstants.TokenTypeHints.AccessToken or OpenIddictConstants.TokenTypeHints.IdToken))
            return default;

        var wanted = OidcSigningAlgorithmPolicy.ResolveClientOverride(configuration, context.ClientId);
        if (wanted is null || string.Equals(context.SigningCredentials?.Algorithm, wanted, StringComparison.Ordinal))
            return default;

        var credentials = OidcSigningAlgorithmPolicy.FindCredentials(context.Options.SigningCredentials, wanted);
        if (credentials is null)
        {
            // Fail safe: keep the default key rather than failing the sign-in.
            logger.LogWarning(
                "Signing algorithm override {Algorithm} for client {ClientId} ignored: no such signing key is configured.",
                wanted, context.ClientId);
            return default;
        }

        context.SigningCredentials = credentials;
        return default;
    }
}

/// <summary>
/// Per-client access-token audience restriction (<c>Oidc:AccessTokenAudiences:{clientId}</c>, a
/// list). When set, the access token's <c>aud</c> is narrowed to the configured audiences that
/// the token would carry anyway (the resources of the granted scopes, or the workload role
/// audience), so it can only shrink, never widen. When nothing is left the sign-in is refused
/// with <c>invalid_target</c> instead of minting a token no resource server accepts.
/// Clients without an entry keep today's audiences.
/// </summary>
public static class AccessTokenAudiencePolicy
{
    public const string Section = "Oidc:AccessTokenAudiences";

    /// <summary>The configured audiences for the client, or null when the client has no restriction.</summary>
    public static IReadOnlyList<string>? ResolveAllowedAudiences(IConfiguration? configuration, string? clientId)
    {
        if (configuration is null || string.IsNullOrWhiteSpace(clientId) || clientId.Contains(':', StringComparison.Ordinal))
            return null;

        var values = configuration.GetSection($"{Section}:{clientId}").GetChildren()
            .Select(child => child.Value?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return values.Length == 0 ? null : values;
    }

    /// <summary>Audiences of the token that are also allowed, in the token's order.</summary>
    public static IReadOnlyList<string> Restrict(IEnumerable<string> current, IReadOnlyList<string> allowed)
        => current.Where(audience => allowed.Contains(audience, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
}

public sealed class AccessTokenAudienceRestrictionHandler(
    IConfiguration configuration,
    ILogger<AccessTokenAudienceRestrictionHandler> logger)
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; }
        = OpenIddictServerHandlerDescriptor.CreateBuilder<OpenIddictServerEvents.ProcessSignInContext>()
            .UseSingletonHandler<AccessTokenAudienceRestrictionHandler>()
            // After OpenIddict built the access token principal (and its audiences),
            // well before the access token is generated.
            .SetOrder(OpenIddictServerHandlers.PrepareAccessTokenPrincipal.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.GenerateAccessToken || context.AccessTokenPrincipal is not { } principal)
            return default;

        var allowed = AccessTokenAudiencePolicy.ResolveAllowedAudiences(configuration, context.ClientId);
        if (allowed is null)
            return default;

        var current = principal.GetAudiences();
        var restricted = AccessTokenAudiencePolicy.Restrict(current, allowed);
        if (restricted.Count == 0)
        {
            logger.LogWarning(
                "Access token for client {ClientId} refused: none of its audiences [{Current}] is in {Section}.",
                context.ClientId, string.Join(' ', current), AccessTokenAudiencePolicy.Section);
            context.Reject(
                error: "invalid_target",
                description: "None of the requested resources is allowed for this client.");
            return default;
        }

        principal.SetAudiences(restricted);
        return default;
    }
}
