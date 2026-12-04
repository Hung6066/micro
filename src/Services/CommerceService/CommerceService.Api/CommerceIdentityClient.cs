using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using His.Hope.CommerceService.Api.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace His.Hope.CommerceService.Api;

/// <summary>
/// Client-credentials tokens for CommerceService's workload client in IdentityService (configured in
/// <see cref="CommerceBuyerInvitationOptions"/>), one cached token per scope. A client that lacks one scope still
/// gets tokens for the others.
/// </summary>
public sealed class CommerceIdentityTokens(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<CommerceBuyerInvitationOptions> options,
    ILogger<CommerceIdentityTokens> logger)
{
    public const string HttpClientName = "commerce-identity";
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAt)> _tokens = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CommerceBuyerInvitationOptions Settings => options.CurrentValue;

    public HttpClient CreateClient() => httpClientFactory.CreateClient(HttpClientName);

    public async Task<string?> TokenAsync(string scope, CancellationToken cancellationToken)
    {
        if (Fresh(scope) is { } cached) return cached;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (Fresh(scope) is { } raced) return raced;
            var settings = options.CurrentValue;
            using var response = await CreateClient().PostAsync(settings.ResolvedTokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = settings.ClientId,
                ["client_secret"] = settings.ClientSecret,
                ["scope"] = scope,
            }), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Client-credentials token request for scope {Scope} failed with {Status}", scope, (int)response.StatusCode);
                return null;
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var token = document.RootElement.GetProperty("access_token").GetString();
            if (string.IsNullOrEmpty(token)) return null;
            var lifetime = document.RootElement.TryGetProperty("expires_in", out var expires) ? expires.GetInt32() : 300;
            _tokens[scope] = (token, DateTimeOffset.UtcNow.AddSeconds(lifetime));
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? Fresh(string scope) =>
        _tokens.TryGetValue(scope, out var entry) && entry.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1) ? entry.Token : null;
}

/// <summary>
/// Asks IdentityService whether a support elevation id sent on a cross-tenant write is approved for this operator,
/// these tenants and every permission the endpoint requires. Fails closed: not configured, IdentityService down or
/// any doubt answers "not approved". A yes is cached for at most 30 seconds (never past the elevation's expiry).
/// </summary>
public sealed class IdentitySupportElevationVerifier(
    CommerceIdentityTokens identity,
    IMemoryCache cache,
    ILogger<IdentitySupportElevationVerifier> logger) : ICommerceSupportElevationVerifier
{
    public const string Scope = "identity.support-elevations.verify";
    private const string PermissionPolicyPrefix = "Permission:";

    public async Task<bool> IsApprovedAsync(HttpContext context, Guid elevationId, string sourceTenant, string targetTenant, CancellationToken cancellationToken)
    {
        if (!identity.Settings.Configured) return false;
        var operatorUserId = context.User.GetUserId();
        if (string.IsNullOrWhiteSpace(operatorUserId)) return false;
        var permissions = RequiredPermissions(context);
        if (permissions.Length == 0) return false;

        var key = $"commerce:elevation:{elevationId:N}:{operatorUserId}:{sourceTenant}:{targetTenant}:{string.Join(',', permissions)}";
        if (cache.TryGetValue(key, out bool approved) && approved) return true;

        try
        {
            var token = await identity.TokenAsync(Scope, cancellationToken);
            if (token is null) return false;
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"{identity.Settings.IdentityBaseUrl.TrimEnd('/')}/api/v1/internal/support-elevations/verify")
            {
                Content = JsonContent.Create(new { elevationId, operatorUserId, sourceTenant, targetTenant, permissions }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await identity.CreateClient().SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Support elevation verification failed with {Status}", (int)response.StatusCode);
                return false;
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("approved", out var answer) || answer.ValueKind != JsonValueKind.True)
                return false;
            var until = DateTimeOffset.UtcNow.AddSeconds(30);
            if (document.RootElement.TryGetProperty("expiresAt", out var expiresAt) && expiresAt.TryGetDateTimeOffset(out var elevationEnd) && elevationEnd < until)
                until = elevationEnd;
            if (until > DateTimeOffset.UtcNow)
                cache.Set(key, true, until);
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(exception, "Support elevation verification could not reach IdentityService");
            return false;
        }
    }

    /// <summary>The permissions the matched endpoint demands (its "Permission:" policies); writes always demand some.</summary>
    internal static string[] RequiredPermissions(HttpContext context) =>
        (context.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>() ?? [])
            .Select(data => data.Policy)
            .Where(policy => policy is not null && policy.StartsWith(PermissionPolicyPrefix, StringComparison.Ordinal))
            .Select(policy => policy![PermissionPolicyPrefix.Length..])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
}
