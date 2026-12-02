namespace His.Hope.SharedKernel.Protocol;

/// <summary>
/// Redis key formats of the access-token revocation state that IdentityService writes and every
/// service reads (shared JWT revocation check). The writer (IdentityService, the shared token
/// blacklist) and the reader use these members so the formats cannot drift apart.
/// </summary>
/// <remarks>
/// Physical keys:
/// <list type="bullet">
/// <item><c>{Redis:KeyPrefix}HisHope:identity-service:HisHope:token_blacklist:{jti}</c> — hash written by
/// <c>IDistributedCache</c> (field <c>data</c> = JSON); present = the token id is revoked.</item>
/// <item><c>{Redis:KeyPrefix}HisHope:identity-service:HisHope:user_revocation:{userId}</c> — hash, field
/// <c>data</c> = UTC round-trip ("O") timestamp; tokens of the user issued at or before it are revoked.</item>
/// <item><c>{Redis:KeyPrefix}HisHope:identity-service:HisHope:device_revocation:{deviceId}</c> — hash, field
/// <c>data</c> = UTC round-trip timestamp; tokens carrying <c>known_device_id</c> issued at or before it are revoked.</item>
/// <item><c>{Redis:KeyPrefix}hishop:known-device:signed-out:{deviceId:N}</c> — string, Unix seconds of the
/// remote sign-out of that device.</item>
/// <item><c>{Redis:KeyPrefix}hishop:identity:security-version:{userId}</c> — string, a 5-second read-through
/// cache of the account's security stamp (source of truth is IdentityService's database).</item>
/// </list>
/// </remarks>
public static class IdentityRevocationKeys
{
    /// <summary>Service name IdentityService registers the platform (and its distributed cache) under.</summary>
    public const string IdentityServiceName = "identity-service";

    /// <summary>Hash field in which <c>Microsoft.Extensions.Caching.StackExchangeRedis</c> stores the value.</summary>
    public const string DistributedCacheDataField = "data";

    /// <summary>Claim of IdentityService tokens issued to a known (signed-in) device.</summary>
    public const string KnownDeviceClaim = "known_device_id";

    public const string TokenBlacklistPrefix = "HisHope:token_blacklist:";
    public const string UserRevocationPrefix = "HisHope:user_revocation:";
    public const string DeviceRevocationPrefix = "HisHope:device_revocation:";
    public const string KnownDeviceSignedOutPrefix = "hishop:known-device:signed-out:";
    public const string SecurityVersionPrefix = "hishop:identity:security-version:";

    /// <summary>
    /// <c>IDistributedCache</c> instance name of a service: every cache key of the service is
    /// stored under this prefix (see <c>AddHisHopeEnterpriseInfrastructure</c>).
    /// </summary>
    public static string DistributedCacheInstanceName(string redisKeyPrefix, string serviceName) =>
        $"{redisKeyPrefix}HisHope:{serviceName}:";

    /// <summary>Logical (distributed-cache) key of a revoked token id.</summary>
    public static string TokenBlacklistKey(string jti) => TokenBlacklistPrefix + jti;

    /// <summary>Logical (distributed-cache) key of the "tokens revoked before" time of a user.</summary>
    public static string UserRevocationKey(string userId) => UserRevocationPrefix + userId;

    /// <summary>Logical (distributed-cache) key of the "tokens revoked before" time of a known device.</summary>
    public static string DeviceRevocationKey(string deviceId) =>
        DeviceRevocationPrefix + deviceId.Trim().ToLowerInvariant();

    /// <summary>Redis key of the remote sign-out marker of a known device.</summary>
    public static string KnownDeviceSignedOutKey(Guid deviceId) => $"{KnownDeviceSignedOutPrefix}{deviceId:N}";

    /// <summary>Redis key of the cached security stamp of a user.</summary>
    public static string SecurityVersionKey(Guid userId) => $"{SecurityVersionPrefix}{userId}";
}
