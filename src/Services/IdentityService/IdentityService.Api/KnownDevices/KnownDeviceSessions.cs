using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using His.Hope.Bff.Core.Authentication;
using His.Hope.IdentityService.Application.KnownDevices;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.SharedKernel.Protocol;
using StackExchange.Redis;

namespace His.Hope.IdentityService.Api.KnownDevices;

/// <summary>
/// Binding between sessions and known devices. Every completed sign-in puts the device id
/// on the sign-in cookie (claim <c>known_device_id</c>); the BFF session exchange copies it
/// into <see cref="SessionData.KnownDeviceId"/> and the session token. Signing a device out
/// deletes its BFF sessions and records a sign-out time that the sign-in cookie validation
/// honours, so only that device loses its session.
/// </summary>
public static class KnownDeviceSessions
{
    private static readonly TimeSpan SignedOutMarkerLifetime = TimeSpan.FromDays(2);

    public static string SignedOutKey(Guid deviceId) => IdentityRevocationKeys.KnownDeviceSignedOutKey(deviceId);

    public static Guid? ReadDeviceClaim(ClaimsPrincipal? principal) =>
        Guid.TryParse(principal?.FindFirst(UnfamiliarDevicePolicy.DeviceClaim)?.Value, out var id) ? id : null;

    /// <summary>
    /// The device of the caller's session: the BFF session's KnownDeviceId when the request
    /// carries a live session of the same user, otherwise the device claim of the principal.
    /// </summary>
    public static async Task<Guid?> ResolveSessionDeviceIdAsync(HttpContext context, IDatabase redis, Guid userId)
    {
        var sessionId = context.Request.Cookies[HisHopeProtocolConstants.Cookies.BrowserSession];
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            var session = Parse(await redis.StringGetAsync($"session:{sessionId}"));
            if (session is not null && !session.IsExpired &&
                string.Equals(session.UserId, userId.ToString(), StringComparison.OrdinalIgnoreCase) &&
                session.KnownDeviceId is { } bound)
                return bound;
        }

        return ReadDeviceClaim(context.User);
    }

    /// <summary>
    /// Puts <paramref name="deviceId"/> on the caller's live hishop_sid session of the same
    /// user (e.g. the pending-MFA session created on /Account/*), keeping its expiry.
    /// Best effort: a Redis failure leaves the session as it was.
    /// </summary>
    public static async Task BindBrowserSessionAsync(HttpContext context, IDatabase redis, Guid userId, Guid deviceId)
    {
        var sessionId = context.Request.Cookies[HisHopeProtocolConstants.Cookies.BrowserSession];
        if (string.IsNullOrWhiteSpace(sessionId))
            return;
        try
        {
            var key = $"session:{sessionId}";
            var session = Parse(await redis.StringGetAsync(key));
            if (session is null || session.IsExpired || session.KnownDeviceId == deviceId ||
                !string.Equals(session.UserId, userId.ToString(), StringComparison.OrdinalIgnoreCase))
                return;
            var ttl = await redis.KeyTimeToLiveAsync(key);
            if (ttl is not { } remaining || remaining <= TimeSpan.Zero)
                return;
            await redis.StringSetAsync(key, JsonSerializer.Serialize(session with { KnownDeviceId = deviceId }), remaining);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            context.RequestServices?.GetService<ILogger<KnownDeviceRegistry>>()?
                .LogWarning(exception, "Browser session could not be bound to known device {DeviceId}.", deviceId);
        }
    }

    /// <summary>Live, token-bearing BFF sessions of the user, grouped by known device.</summary>
    public static async Task<Dictionary<Guid, int>> CountLiveSessionsAsync(IDatabase redis, IUserSessionTracker tracker, Guid userId)
    {
        var counts = new Dictionary<Guid, int>();
        foreach (var (_, session) in await ReadSessionsAsync(redis, tracker, userId))
        {
            if (session.KnownDeviceId is { } deviceId && !session.IsExpired && !string.IsNullOrWhiteSpace(session.Jwt))
                counts[deviceId] = counts.GetValueOrDefault(deviceId) + 1;
        }
        return counts;
    }

    /// <summary>Ends every session of one device and returns the number of BFF sessions removed.</summary>
    public static async Task<int> SignOutDeviceAsync(
        IDatabase redis, IUserSessionTracker tracker, RedisRefreshTokenStore? refreshTokens,
        SessionTokenProtector? protector, Guid userId, Guid deviceId, CancellationToken ct,
        His.Hope.Infrastructure.Security.ITokenBlacklistService? tokenBlacklist = null)
    {
        var removed = 0;
        foreach (var (sessionId, session) in await ReadSessionsAsync(redis, tracker, userId))
        {
            if (session.KnownDeviceId != deviceId)
                continue;
            if (!string.IsNullOrWhiteSpace(session.RefreshToken) && refreshTokens is not null && protector is not null)
            {
                try
                {
                    await refreshTokens.RevokeAsync(protector.Unprotect(session.RefreshToken), ct);
                }
                catch (System.Security.Cryptography.CryptographicException)
                {
                    // A legacy or unreadable refresh token cannot be used either.
                }
            }
            await redis.KeyDeleteAsync($"session:{sessionId}");
            await tracker.RemoveSessionAsync(userId.ToString(), sessionId);
            removed++;
        }

        // The sign-in cookie of that browser carries the device claim; it is refused when it
        // was issued at or before this time (see IsSignedOutAsync).
        // The same marker refuses access tokens carrying the device claim in IdentityService
        // (SecurityVersionMiddleware); the shared device revocation timestamp does it in the
        // services that use the shared token blacklist check.
        await redis.StringSetAsync(
            SignedOutKey(deviceId),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            SignedOutMarkerLifetime);
        if (tokenBlacklist is not null)
            await tokenBlacklist.RevokeDeviceTokensAsync(deviceId.ToString(), ct);
        return removed;
    }

    /// <summary>Ends every tracked BFF session of the user (used by "Không phải tôi").</summary>
    public static async Task<int> DeleteAllSessionsAsync(IDatabase redis, IUserSessionTracker tracker, Guid userId)
    {
        var sessionIds = await tracker.GetUserSessionsAsync(userId.ToString());
        if (sessionIds.Length > 0)
            await redis.KeyDeleteAsync(sessionIds.Select(id => (RedisKey)$"session:{id}").ToArray());
        await tracker.ClearUserSessionsAsync(userId.ToString());
        return sessionIds.Length;
    }

    /// <summary>True when the principal's device was signed out after the principal was issued.</summary>
    public static async Task<bool> IsSignedOutAsync(IDatabase redis, ClaimsPrincipal principal)
    {
        if (ReadDeviceClaim(principal) is not { } deviceId)
            return false;
        if (await ReadSignedOutAtAsync(redis, deviceId) is not { } signedOutAt)
            return false;
        return !long.TryParse(principal.FindFirst("auth_time")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var authTime) ||
            authTime <= signedOutAt;
    }

    /// <summary>
    /// True when a bearer token carries the device claim of a device signed out at or after
    /// the token's iat (auth_time when iat is missing). A token without the claim is unaffected.
    /// </summary>
    public static async Task<bool> IsTokenOfSignedOutDeviceAsync(IDatabase redis, ClaimsPrincipal principal)
    {
        if (ReadDeviceClaim(principal) is not { } deviceId)
            return false;
        if (await ReadSignedOutAtAsync(redis, deviceId) is not { } signedOutAt)
            return false;
        var issued = principal.FindFirst("iat")?.Value ?? principal.FindFirst("auth_time")?.Value;
        return !long.TryParse(issued, NumberStyles.Integer, CultureInfo.InvariantCulture, out var issuedAt) ||
            issuedAt <= signedOutAt;
    }

    private static async Task<long?> ReadSignedOutAtAsync(IDatabase redis, Guid deviceId)
    {
        var marker = await redis.StringGetAsync(SignedOutKey(deviceId));
        return marker.HasValue && long.TryParse(marker.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var signedOutAt)
            ? signedOutAt
            : null;
    }

    private static async Task<List<(string SessionId, SessionData Session)>> ReadSessionsAsync(
        IDatabase redis, IUserSessionTracker tracker, Guid userId)
    {
        var result = new List<(string, SessionData)>();
        foreach (var sessionId in await tracker.GetUserSessionsAsync(userId.ToString()))
        {
            var session = Parse(await redis.StringGetAsync($"session:{sessionId}"));
            if (session is not null && string.Equals(session.UserId, userId.ToString(), StringComparison.OrdinalIgnoreCase))
                result.Add((sessionId, session));
        }
        return result;
    }

    private static SessionData? Parse(RedisValue raw)
    {
        if (!raw.HasValue)
            return null;
        try
        {
            return JsonSerializer.Deserialize<SessionData>(raw.ToString());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
