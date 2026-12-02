using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using StackExchange.Redis;

namespace His.Hope.ApiGateway;

/// <summary>
/// Reads the BFF browser sessions and the Data Protection key ring that IdentityService owns.
/// <para>
/// On Openship every service has its own Redis key prefix (<c>Redis:KeyPrefix</c>) and an ACL limited
/// to it, and the shared <see cref="IConnectionMultiplexer"/> prepends that prefix to every key. The
/// sessions (<c>session:{id}</c>) and the key ring are written by IdentityService under its own prefix,
/// so the gateway reads them by their absolute names through a read-only script (keys travel as
/// arguments and bypass the per-service prefix, like <c>RedisTokenRevocationStore</c>). The gateway's
/// Redis user needs a read-only grant on exactly these keys.
/// </para>
/// <para>
/// Without <see cref="ConfigurationKey"/> (local compose: one Redis user, no prefix) the gateway keeps
/// reading its own namespace, which is the same keyspace IdentityService writes there.
/// </para>
/// </summary>
public sealed class IdentitySessionRedis
{
    /// <summary>IdentityService's <c>Redis:KeyPrefix</c>, e.g. <c>proj_x:svc_identity:production:</c>.</summary>
    public const string ConfigurationKey = "Gateway:IdentityRedisKeyPrefix";

    internal const string GetScript = "return redis.call('GET', ARGV[1])";
    internal const string ListScript = "return redis.call('LRANGE', ARGV[1], 0, -1)";

    private readonly IConnectionMultiplexer _redis;

    public IdentitySessionRedis(IConnectionMultiplexer redis, string? identityKeyPrefix)
    {
        _redis = redis;
        IdentityKeyPrefix = string.IsNullOrWhiteSpace(identityKeyPrefix) ? null : identityKeyPrefix.Trim();
    }

    /// <summary>Null when the gateway reads its own namespace (no cross-prefix read configured).</summary>
    public string? IdentityKeyPrefix { get; }

    public static string? ReadPrefix(IConfiguration configuration) => configuration[ConfigurationKey];

    /// <summary>
    /// The session JSON, or null when there is none. A Redis refusal (for example a missing read
    /// grant) is logged and treated as "no session": the request then reaches the downstream
    /// service without a bearer (401) instead of failing every cookie request with a 500.
    /// </summary>
    public async Task<string?> GetSessionJsonAsync(string sessionId, ILogger? logger = null)
    {
        var key = $"session:{sessionId}";
        try
        {
            if (IdentityKeyPrefix is null)
            {
                var local = await _redis.GetDatabase().StringGetAsync(key);
                return local.HasValue ? (string?)local : null;
            }

            var result = await _redis.GetDatabase().ScriptEvaluateAsync(GetScript, keys: [], values: [IdentityKeyPrefix + key]);
            return result.IsNull ? null : (string?)result;
        }
        catch (RedisServerException exception)
        {
            logger?.LogWarning("Browser session could not be read from IdentityService's Redis namespace ({Reason}).",
                exception.Message);
            return null;
        }
    }

    /// <summary>Read-only view of IdentityService's key ring for <c>KeyManagementOptions.XmlRepository</c>.</summary>
    public IXmlRepository CreateKeyRingRepository(string keyRingName)
    {
        if (IdentityKeyPrefix is null)
            throw new InvalidOperationException($"{ConfigurationKey} is not set; use the gateway's own key ring.");
        return new ReadOnlyKeyRingRepository(_redis, IdentityKeyPrefix + keyRingName);
    }

    internal sealed class ReadOnlyKeyRingRepository(IConnectionMultiplexer redis, string absoluteKey) : IXmlRepository
    {
        public IReadOnlyCollection<XElement> GetAllElements()
        {
            var result = redis.GetDatabase().ScriptEvaluate(ListScript, keys: [], values: [absoluteKey]);
            if (result.IsNull)
                return [];
            return ((RedisResult[])result!)
                .Select(item => (string?)item)
                .Where(xml => !string.IsNullOrWhiteSpace(xml))
                .Select(xml => XElement.Parse(xml!))
                .ToArray();
        }

        // IdentityService generates and rotates the keys; the gateway only consumes them, and its
        // Redis grant is read-only. Automatic key generation is disabled, so this is never reached
        // in normal operation.
        public void StoreElement(XElement element, string friendlyName) =>
            throw new InvalidOperationException(
                "The gateway reads IdentityService's Data Protection key ring and never writes it.");
    }
}
