using System.Security.Cryptography;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Application.Security;
using Microsoft.AspNetCore.WebUtilities;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.Endpoints;

/// <summary>
/// Pushed sign-in requests for the BFF SPAs, the BFF counterpart of OAuth PAR (RFC 9126).
/// Instead of putting <c>returnUrl</c> and <c>spaOrigin</c> on the <c>/Account/Login</c> URL,
/// the SPA posts its return URL here first. The server takes the SPA origin from the request's
/// <c>Origin</c> header (never from a client-supplied value), validates the pair against the
/// redirect allowlist, keeps it in Redis for a few minutes and binds it to this browser with an
/// HttpOnly cookie. The browser then opens <c>/Account/Login?login_request=&lt;id&gt;</c>, which
/// resolves only when the same browser presents the matching cookie. A forged or replayed link
/// in another browser falls back to the default return URL.
/// </summary>
public static class LoginRequestEndpoints
{
    public const string QueryParameter = "login_request";
    public const string CookieName = "hishop_login_req";
    private const string KeyPrefix = "login_request:";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public sealed record LoginRequest(string ReturnUrl, string? SpaOrigin);

    private sealed record CreateLoginRequest(string? ReturnUrl);

    public static void MapLoginRequestEndpoints(this RouteGroupBuilder auth)
    {
        auth.MapPost(IdentityApiRoutes.LoginRequestsSegment, async (
            HttpContext httpContext,
            CreateLoginRequest? request,
            IConfiguration configuration,
            IConnectionMultiplexer redis) =>
        {
            var origin = httpContext.Request.Headers.Origin.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(origin) ||
                !Uri.TryCreate(origin, UriKind.Absolute, out var originUri) ||
                originUri.GetLeftPart(UriPartial.Authority) != origin.TrimEnd('/'))
                return Results.BadRequest(new { errorCode = "origin_required", error = "A browser Origin header is required." });

            var requested = request?.ReturnUrl;
            if (string.IsNullOrWhiteSpace(requested) || requested.Length > 2048)
                return Results.BadRequest(new { errorCode = "invalid_return_url", error = "A return URL is required." });

            var resolved = AuthenticationRedirectValidator.ResolveSafeReturnUrl(requested, configuration, null, origin);
            if (!string.Equals(resolved, requested, StringComparison.Ordinal))
                return Results.BadRequest(new { errorCode = "invalid_return_url", error = "The return URL is not allowed." });

            var id = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            await redis.GetDatabase().StringSetAsync(
                KeyPrefix + id,
                JsonSerializer.Serialize(new LoginRequest(resolved, origin.TrimEnd('/'))),
                Lifetime);

            httpContext.Response.Cookies.Append(CookieName, id, new CookieOptions
            {
                HttpOnly = true,
                Secure = httpContext.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/Account",
                MaxAge = Lifetime,
            });
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { loginRequest = id, expiresIn = (int)Lifetime.TotalSeconds });
        })
        .AllowAnonymous()
        .RequireRateLimiting("auth")
        .WithOpenApi();
    }

    /// <summary>
    /// The pushed request named by <c>login_request</c>, or null when it is unknown, expired or
    /// not bound to this browser (cookie missing or different).
    /// </summary>
    public static async Task<LoginRequest?> TryResolveAsync(HttpContext httpContext, IConnectionMultiplexer redis)
    {
        var id = httpContext.Request.Query[QueryParameter].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64)
            return null;
        var cookie = httpContext.Request.Cookies[CookieName];
        if (cookie is null ||
            !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(cookie),
                System.Text.Encoding.ASCII.GetBytes(id)))
            return null;

        var stored = await redis.GetDatabase().StringGetAsync(KeyPrefix + id);
        if (stored.IsNullOrEmpty)
            return null;
        try
        {
            return JsonSerializer.Deserialize<LoginRequest>(stored.ToString());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
