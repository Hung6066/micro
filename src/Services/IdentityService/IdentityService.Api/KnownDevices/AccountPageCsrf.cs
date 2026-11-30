using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using His.Hope.Bff.Core.Authentication;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.KnownDevices;

/// <summary>
/// CSRF for the cookie-authenticated self-service JSON calls (the /Account/Devices page).
/// The IdentityService sign-in cookie is SameSite=Lax on the parent domain, so a sibling
/// origin can make the browser send it; a state-changing call that authenticates with that
/// cookie must therefore present X-CSRF-Token with either
/// <list type="bullet">
/// <item>the page token embedded in /Account/Devices (DataProtection, bound to the user, 8 h), or</item>
/// <item>the CSRF token of the caller's live hishop_sid session of the same user.</item>
/// </list>
/// A request with an Authorization header is not cookie-authenticated: an explicit bearer
/// cannot be attached by another site, and the hishop_sid bridge only injects the session
/// token after it has checked the session CSRF token itself.
/// </summary>
public static class AccountPageCsrf
{
    public const string ErrorCode = "csrf_token_invalid";
    private const string Purpose = "HisHope.AccountDevices.Csrf.v1";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    public static string Create(IDataProtectionProvider provider, Guid userId) =>
        provider.CreateProtector(Purpose).ToTimeLimitedDataProtector()
            .Protect($"{userId:N}|{Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}", Lifetime);

    public static bool IsValidPageToken(IDataProtectionProvider provider, string? token, Guid userId)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 1024)
            return false;
        try
        {
            var payload = provider.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(token);
            var separator = payload.IndexOf('|');
            return separator > 0 && Guid.TryParseExact(payload[..separator], "N", out var tokenUser) && tokenUser == userId;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Endpoint filter: 403 for a cookie-authenticated call without a valid token.</summary>
    public static RouteHandlerBuilder RequireCookieCsrf(this RouteHandlerBuilder builder) =>
        builder.AddEndpointFilter(async (invocation, next) =>
        {
            var httpContext = invocation.HttpContext;
            if (await IsAllowedAsync(httpContext))
                return await next(invocation);
            return Results.Json(new { errorCode = ErrorCode }, statusCode: StatusCodes.Status403Forbidden);
        });

    public static async Task<bool> IsAllowedAsync(HttpContext httpContext)
    {
        if (HttpMethods.IsGet(httpContext.Request.Method) || HttpMethods.IsHead(httpContext.Request.Method) ||
            HttpMethods.IsOptions(httpContext.Request.Method))
            return true;
        if (!string.IsNullOrEmpty(httpContext.Request.Headers.Authorization.ToString()))
            return true;
        if (httpContext.User.Identity?.IsAuthenticated != true)
            return true; // The endpoint answers 401 itself.

        var presented = httpContext.Request.Headers[HisHopeProtocolConstants.Headers.CsrfToken].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(presented))
            return false;
        var subject = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue(HisHopeProtocolConstants.Claims.Subject);
        if (!Guid.TryParse(subject, out var userId))
            return false;

        var services = httpContext.RequestServices;
        if (IsValidPageToken(services.GetRequiredService<IDataProtectionProvider>(), presented, userId))
            return true;

        var sessionId = httpContext.Request.Cookies[HisHopeProtocolConstants.Cookies.BrowserSession];
        if (string.IsNullOrWhiteSpace(sessionId))
            return false;
        var raw = await services.GetRequiredService<IConnectionMultiplexer>().GetDatabase().StringGetAsync($"session:{sessionId}");
        if (!raw.HasValue)
            return false;
        try
        {
            var session = JsonSerializer.Deserialize<SessionData>(raw.ToString());
            return session is not null && !session.IsExpired &&
                string.Equals(session.UserId, userId.ToString(), StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(session.CsrfToken) &&
                CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(session.CsrfToken), Encoding.UTF8.GetBytes(presented));
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
