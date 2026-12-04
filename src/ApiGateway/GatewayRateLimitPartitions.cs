using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace His.Hope.ApiGateway;

/// <summary>
/// Gateway rate limits: every request counts against its client IP (RateLimiting:MaxRequestsPerIp), and a request
/// that carries a credential (Authorization header, or the BFF session cookie) also counts against that credential
/// (RateLimiting:MaxRequestsPerUser), so one token cannot exceed its budget by spreading calls over many IPs.
/// The gateway does not validate tokens; it only hashes the raw value. A forged token adds a second limit, it never
/// removes the IP limit, so it cannot be used to get more capacity.
/// </summary>
internal static class GatewayRateLimitPartitions
{
    public static PartitionedRateLimiter<HttpContext> Create(IConfiguration configuration)
    {
        var window = TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue("RateLimiting:WindowMinutes", 1)));
        var queue = Math.Max(0, configuration.GetValue("RateLimiting:QueueLimit", 25));
        var perIp = Math.Max(1, configuration.GetValue("RateLimiting:MaxRequestsPerIp", 1000));
        var perUser = Math.Max(1, configuration.GetValue("RateLimiting:MaxRequestsPerUser", 2000));

        var byIp = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions { PermitLimit = perIp, Window = window, QueueLimit = queue }));

        var byCredential = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            CredentialKey(context) is { } key
                ? RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: key,
                    factory: _ => new FixedWindowRateLimiterOptions { PermitLimit = perUser, Window = window, QueueLimit = queue })
                : RateLimitPartition.GetNoLimiter("anonymous"));

        return PartitionedRateLimiter.CreateChained(byIp, byCredential);
    }

    /// <summary>A short hash of the credential the request presents, or null for an anonymous request.</summary>
    internal static string? CredentialKey(HttpContext context)
    {
        var credential = context.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(credential))
            credential = context.Request.Cookies.TryGetValue(His.Hope.SharedKernel.Protocol.HisHopeProtocolConstants.Cookies.BrowserSession, out var session) ? session : null;
        if (string.IsNullOrWhiteSpace(credential)) return null;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(credential.Trim()));
        return "cred:" + Convert.ToHexString(hash, 0, 16);
    }
}
