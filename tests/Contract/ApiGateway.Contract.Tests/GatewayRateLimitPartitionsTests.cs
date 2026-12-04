using System.Net;
using System.Threading.RateLimiting;
using FluentAssertions;
using His.Hope.ApiGateway;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ApiGateway.Contract.Tests;

public sealed class GatewayRateLimitPartitionsTests
{
    private static PartitionedRateLimiter<HttpContext> Limiter(int perIp, int perUser) =>
        GatewayRateLimitPartitions.Create(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RateLimiting:MaxRequestsPerIp"] = perIp.ToString(),
            ["RateLimiting:MaxRequestsPerUser"] = perUser.ToString(),
            ["RateLimiting:QueueLimit"] = "0",
        }).Build());

    private static HttpContext Request(string ip, string? token = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        if (token is not null) context.Request.Headers.Authorization = "Bearer " + token;
        return context;
    }

    private static bool Acquire(PartitionedRateLimiter<HttpContext> limiter, HttpContext context) =>
        limiter.AttemptAcquire(context).IsAcquired;

    [Fact]
    public void One_token_is_limited_across_ips()
    {
        using var limiter = Limiter(perIp: 100, perUser: 2);
        Acquire(limiter, Request("10.0.0.1", "token-a")).Should().BeTrue();
        Acquire(limiter, Request("10.0.0.2", "token-a")).Should().BeTrue();
        Acquire(limiter, Request("10.0.0.3", "token-a")).Should().BeFalse();
        Acquire(limiter, Request("10.0.0.3", "token-b")).Should().BeTrue();
    }

    [Fact]
    public void Changing_tokens_does_not_lift_the_ip_limit()
    {
        using var limiter = Limiter(perIp: 2, perUser: 100);
        Acquire(limiter, Request("10.0.0.9", "t1")).Should().BeTrue();
        Acquire(limiter, Request("10.0.0.9", "t2")).Should().BeTrue();
        Acquire(limiter, Request("10.0.0.9", "t3")).Should().BeFalse();
    }

    [Fact]
    public void Anonymous_requests_only_count_against_the_ip()
    {
        GatewayRateLimitPartitions.CredentialKey(Request("10.0.0.5")).Should().BeNull();
        GatewayRateLimitPartitions.CredentialKey(Request("10.0.0.5", "x")).Should().StartWith("cred:").And.NotContain("x");
    }
}
