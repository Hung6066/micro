using System.Text.Json;
using His.Hope.Contracts.Identity;
using Microsoft.AspNetCore.WebUtilities;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace His.Hope.IdentityService.Api.Services;

/// <summary>The parameters of an authorize request that the consent, login and MFA pages act on.</summary>
public sealed record OidcAuthorizeRequestSnapshot(
    string ClientId,
    string RedirectUri,
    IReadOnlyList<string> Scopes,
    string State,
    bool IsPushed);

/// <summary>
/// Reads an <c>/connect/authorize</c> return URL. A plain request carries its parameters in the
/// query string. A pushed authorization request (RFC 9126) carries only <c>client_id</c> and
/// <c>request_uri</c>: its parameters are read from the request token OpenIddict stored at
/// <c>/connect/par</c>, validated by OpenIddict itself (signature, expiry, not yet redeemed), so
/// nothing on the URL can change what the consent page shows or saves.
/// </summary>
public sealed class OidcAuthorizeRequestReader(
    IOpenIddictServerFactory serverFactory,
    IOpenIddictServerDispatcher serverDispatcher,
    ILogger<OidcAuthorizeRequestReader> logger)
{
    private const int MaxReturnUrlLength = 8192;

    public async ValueTask<OidcAuthorizeRequestSnapshot?> ReadAsync(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl) || returnUrl.Length > MaxReturnUrlLength ||
            !returnUrl.StartsWith(IdentityApiRoutes.OidcAuthorize, StringComparison.Ordinal) ||
            !Uri.TryCreate("http://localhost" + returnUrl, UriKind.Absolute, out var uri))
            return null;

        var query = QueryHelpers.ParseQuery(uri.Query);
        // The parsed query is a dictionary: indexing a missing parameter throws,
        // which turned an incomplete authorize URL into an error page.
        string Read(string key) =>
            query.TryGetValue(key, out var values) ? values.FirstOrDefault() ?? string.Empty : string.Empty;

        var clientId = Read(OpenIddictConstants.Parameters.ClientId);
        var requestUri = Read(OpenIddictConstants.Parameters.RequestUri);
        if (string.IsNullOrEmpty(requestUri))
            return Create(clientId, Read(OpenIddictConstants.Parameters.RedirectUri),
                Read(OpenIddictConstants.Parameters.Scope), Read(OpenIddictConstants.Parameters.State), isPushed: false);

        var pushed = await ReadPushedRequestAsync(requestUri);
        // Same rule as OpenIddict at the authorization endpoint: the client_id of the
        // authorize URL must be the client that pushed the request.
        if (pushed is null || !string.Equals(pushed.ClientId, clientId, StringComparison.Ordinal))
            return null;

        return Create(clientId, pushed.RedirectUri ?? string.Empty, pushed.Scope ?? string.Empty,
            pushed.State ?? string.Empty, isPushed: true);
    }

    private async ValueTask<OpenIddictRequest?> ReadPushedRequestAsync(string requestUri)
    {
        var prefix = OpenIddictConstants.RequestUris.Prefixes.Generic;
        if (!requestUri.StartsWith(prefix, StringComparison.Ordinal) || requestUri.Length == prefix.Length)
            return null;

        var transaction = await serverFactory.CreateTransactionAsync();
        transaction.Request = new OpenIddictRequest();
        var validation = new OpenIddictServerEvents.ValidateTokenContext(transaction)
        {
            Token = requestUri[prefix.Length..],
            ValidTokenTypes = { OpenIddictConstants.TokenTypeHints.Private.RequestToken }
        };
        await serverDispatcher.DispatchAsync(validation);

        if (validation.IsRejected || validation.Principal is null)
        {
            logger.LogInformation("Pushed authorization request_uri could not be read: {Error} {Description}",
                validation.Error, validation.ErrorDescription);
            return null;
        }

        if (!string.Equals(
                validation.Principal.GetClaim(OpenIddictConstants.Claims.Private.RequestTokenType),
                OpenIddictConstants.RequestTokenTypes.Private.PushedAuthorizationRequest,
                StringComparison.Ordinal))
            return null;

        var parameters = validation.Principal.GetClaim(OpenIddictConstants.Claims.Private.RequestParameters);
        if (string.IsNullOrEmpty(parameters))
            return null;

        using var document = JsonDocument.Parse(parameters);
        return new OpenIddictRequest(document.RootElement.Clone());
    }

    private static OidcAuthorizeRequestSnapshot? Create(
        string clientId, string redirectUri, string scope, string state, bool isPushed)
    {
        var scopes = scope
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return !string.IsNullOrWhiteSpace(clientId) &&
               Uri.TryCreate(redirectUri, UriKind.Absolute, out _) &&
               scopes.Count > 0
            ? new OidcAuthorizeRequestSnapshot(clientId, redirectUri, scopes, state, isPushed)
            : null;
    }
}
