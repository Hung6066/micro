using System.Globalization;
using His.Hope.AspNetCore.Authentication.Revocation;
using His.Hope.Infrastructure.Caching;
using His.Hope.SharedKernel.Protocol;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace His.Hope.Infrastructure.Security;

/// <summary>
/// Reads IdentityService's revocation keys (<see cref="IdentityRevocationKeys"/>) from Redis in a
/// single round trip (one read-only Lua script). The keys are absolute — IdentityService's
/// namespace, not this service's — so they travel as script arguments and bypass the per-service
/// key prefix of the shared <see cref="IConnectionMultiplexer"/>. The Redis user of the service
/// must be allowed to read IdentityService's keys (shared project user, or an ACL read grant on
/// <see cref="TokenRevocationOptions.IdentityRedisKeyPrefix"/>); otherwise every read fails with
/// NOPERM and the configured fail mode applies.
/// </summary>
public sealed class RedisTokenRevocationStore : ITokenRevocationStore
{
    // ARGV[1] blacklisted-jti hash, ARGV[2] user revocation hash, ARGV[3] device revocation hash,
    // ARGV[4] known-device signed-out marker (string). Empty argument = not asked.
    internal const string Script = """
        local function hget(key)
          if key == '' then return false end
          return redis.call('HGET', key, ARGV[5])
        end
        local revoked = 0
        if ARGV[1] ~= '' then revoked = redis.call('EXISTS', ARGV[1]) end
        local marker = false
        if ARGV[4] ~= '' then marker = redis.call('GET', ARGV[4]) end
        return { revoked, hget(ARGV[2]), hget(ARGV[3]), marker }
        """;

    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<TokenRevocationOptions> _options;

    public RedisTokenRevocationStore(
        IServiceProvider services,
        IConfiguration configuration,
        IOptionsMonitor<TokenRevocationOptions> options)
    {
        _services = services;
        _configuration = configuration;
        _options = options;
    }

    public async Task<TokenRevocationState> ReadAsync(TokenRevocationQuery query, CancellationToken cancellationToken)
    {
        var redis = _services.GetService<IConnectionMultiplexer>()
            ?? throw new InvalidOperationException("Token revocation check needs an IConnectionMultiplexer; this service has no Redis.");

        var keys = BuildKeys(query, _options.CurrentValue.IdentityRedisKeyPrefix ?? RedisKeyNamespace.GetPrefix(_configuration));
        var result = await redis.GetDatabase().ScriptEvaluateAsync(
            Script,
            keys: [],
            values:
            [
                keys.TokenId, keys.User, keys.Device, keys.KnownDeviceMarker,
                IdentityRevocationKeys.DistributedCacheDataField
            ]).WaitAsync(cancellationToken);

        var parts = (RedisResult[])result!;
        return new TokenRevocationState(
            TokenIdRevoked: (long)parts[0] > 0,
            UserTokensRevokedAt: ParseRoundTrip(parts[1]),
            DeviceTokensRevokedAt: Latest(ParseRoundTrip(parts[2]), ParseUnixSeconds(parts[3])));
    }

    /// <summary>Physical Redis keys for a query, under IdentityService's <c>Redis:KeyPrefix</c>.</summary>
    internal static RevocationKeys BuildKeys(TokenRevocationQuery query, string identityRedisKeyPrefix)
    {
        var cache = IdentityRevocationKeys.DistributedCacheInstanceName(
            identityRedisKeyPrefix, IdentityRevocationKeys.IdentityServiceName);
        return new RevocationKeys(
            TokenId: query.TokenId is { } jti ? cache + IdentityRevocationKeys.TokenBlacklistKey(jti) : string.Empty,
            User: query.Subject is { } subject ? cache + IdentityRevocationKeys.UserRevocationKey(subject) : string.Empty,
            Device: query.KnownDeviceId is { } device
                ? cache + IdentityRevocationKeys.DeviceRevocationKey(device.ToString())
                : string.Empty,
            KnownDeviceMarker: query.KnownDeviceId is { } marker
                ? identityRedisKeyPrefix + IdentityRevocationKeys.KnownDeviceSignedOutKey(marker)
                : string.Empty);
    }

    private static DateTimeOffset? ParseRoundTrip(RedisResult value)
    {
        if (value.IsNull)
            return null;
        return DateTimeOffset.TryParse((string?)value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var timestamp)
            ? timestamp
            : null;
    }

    private static DateTimeOffset? ParseUnixSeconds(RedisResult value) =>
        !value.IsNull && long.TryParse((string?)value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    private static DateTimeOffset? Latest(DateTimeOffset? left, DateTimeOffset? right) =>
        left is null ? right : right is null ? left : left > right ? left : right;

    internal readonly record struct RevocationKeys(string TokenId, string User, string Device, string KnownDeviceMarker);
}

public static class TokenRevocationStoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Redis-backed <see cref="ITokenRevocationStore"/> used by the shared revocation
    /// check. It resolves the service's <see cref="IConnectionMultiplexer"/> lazily.
    /// </summary>
    public static IServiceCollection AddHisHopeTokenRevocationStore(this IServiceCollection services)
    {
        services.AddOptions<TokenRevocationOptions>();
        services.TryAddSingleton<ITokenRevocationStore, RedisTokenRevocationStore>();
        return services;
    }
}
