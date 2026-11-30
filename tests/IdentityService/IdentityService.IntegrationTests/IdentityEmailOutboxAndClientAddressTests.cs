using System.Net;
using System.Text.Json;
using His.Hope.Contracts.Identity;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Api.Middleware;
using His.Hope.IdentityService.Application.Interfaces;
using His.Hope.ServiceDefaults;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Identity e-mail outbox (noop provider keeps the queue, a provider that cannot send yet
/// pauses it, permanent failures are dropped, the queue is bounded) and the opt-in
/// CF-Connecting-IP client address.
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class IdentityEmailOutboxAndClientAddressTests(IdentityServiceTestFixture fixture)
{
    // ─── e-mail outbox ───

    [Fact]
    public async Task Noop_provider_keeps_every_queued_message()
    {
        var (worker, key, status, redis) = CreateWorker(new EmailProviderOptions(), new FakeSender());
        await IdentityEmailOutbox.EnqueueAsync(redis, Message("a@example.test"), key, 100);
        await IdentityEmailOutbox.EnqueueAsync(redis, Message("b@example.test"), key, 100);

        Assert.Equal(IdentityEmailOutboxStep.Held, await worker.ProcessOneAsync(CancellationToken.None));
        Assert.Equal(IdentityEmailOutboxStep.Held, await worker.ProcessOneAsync(CancellationToken.None));

        Assert.Equal(2, await redis.ListLengthAsync(key));
        Assert.Equal(2, status.QueueDepth);
        Assert.False(status.DeliversMail);
        await redis.KeyDeleteAsync(key);
    }

    [Fact]
    public async Task Provider_that_cannot_send_yet_pauses_without_spending_attempts()
    {
        var sender = new FakeSender { Failure = new ExternalProviderNotConfiguredException("External provider API key is missing from Vault.") };
        var (worker, key, status, redis) = CreateWorker(Cloudflare(), sender);
        await IdentityEmailOutbox.EnqueueAsync(redis, Message("first@example.test"), key, 100);
        await IdentityEmailOutbox.EnqueueAsync(redis, Message("second@example.test"), key, 100);

        Assert.Equal(IdentityEmailOutboxStep.Paused, await worker.ProcessOneAsync(CancellationToken.None));
        Assert.True(status.ProviderUnavailable);
        var queued = (await redis.ListRangeAsync(key)).Select(item => JsonSerializer.Deserialize<IdentityEmailMessage>(item.ToString())!).ToList();
        Assert.Equal(2, queued.Count);
        Assert.All(queued, item => Assert.Equal(0, item.Attempts));
        // Still first out once the provider works.
        Assert.Equal("first@example.test", queued[^1].To);

        var health = await new IdentityEmailHealthCheck(status, Environment("Production")).CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Degraded, health.Status);

        sender.Failure = null;
        Assert.Equal(IdentityEmailOutboxStep.Sent, await worker.ProcessOneAsync(CancellationToken.None));
        Assert.Equal("first@example.test", Assert.Single(sender.Sent));
        Assert.False(status.ProviderUnavailable);
        Assert.Equal(1, await redis.ListLengthAsync(key));
        await redis.KeyDeleteAsync(key);
    }

    [Fact]
    public async Task Permanent_failure_is_dropped_and_transient_failure_is_retried()
    {
        var sender = new FakeSender { Failure = new ExternalEmailPermanentFailureException("10202", "refused") };
        var (worker, key, _, redis) = CreateWorker(Cloudflare(), sender);
        await IdentityEmailOutbox.EnqueueAsync(redis, Message("gone@example.test"), key, 100);

        Assert.Equal(IdentityEmailOutboxStep.Dropped, await worker.ProcessOneAsync(CancellationToken.None));
        Assert.Equal(0, await redis.ListLengthAsync(key));

        sender.Failure = new HttpRequestException("429");
        await IdentityEmailOutbox.EnqueueAsync(redis, Message("later@example.test"), key, 100);
        Assert.Equal(IdentityEmailOutboxStep.Retried, await worker.ProcessOneAsync(CancellationToken.None));
        var retried = JsonSerializer.Deserialize<IdentityEmailMessage>((await redis.ListRangeAsync(key)).Single().ToString())!;
        Assert.Equal(1, retried.Attempts);
        await redis.KeyDeleteAsync(key);
    }

    [Fact]
    public async Task Outbox_is_bounded_and_drops_the_oldest()
    {
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var key = $"test:identity-email-outbox:{Guid.NewGuid():N}";
        for (var index = 0; index < 5; index++)
            await IdentityEmailOutbox.EnqueueAsync(redis, Message($"m{index}@example.test"), key, 3);

        var remaining = (await redis.ListRangeAsync(key)).Select(item => JsonSerializer.Deserialize<IdentityEmailMessage>(item.ToString())!.To).ToList();
        Assert.Equal(["m4@example.test", "m3@example.test", "m2@example.test"], remaining);
        await redis.KeyDeleteAsync(key);
    }

    [Fact]
    public async Task Health_reports_noop_only_in_production()
    {
        var status = new IdentityEmailDeliveryStatus(new StaticOptions(new EmailProviderOptions()));
        Assert.Equal(HealthStatus.Degraded,
            (await new IdentityEmailHealthCheck(status, Environment("Production")).CheckHealthAsync(new HealthCheckContext())).Status);
        Assert.Equal(HealthStatus.Healthy,
            (await new IdentityEmailHealthCheck(status, Environment("Development")).CheckHealthAsync(new HealthCheckContext())).Status);
        var delivering = new IdentityEmailDeliveryStatus(new StaticOptions(Cloudflare()));
        Assert.Equal(HealthStatus.Healthy,
            (await new IdentityEmailHealthCheck(delivering, Environment("Production")).CheckHealthAsync(new HealthCheckContext())).Status);
    }

    [Fact]
    public async Task Forgot_password_queues_the_reset_mail_in_the_outbox()
    {
        var email = $"outbox-reset-{Guid.NewGuid():N}@example.com";
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<His.Hope.IdentityService.Domain.Entities.User>>();
            var created = await userManager.CreateAsync(new His.Hope.IdentityService.Domain.Entities.User
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                FirstName = "Reset",
                LastName = "Outbox",
                IsActive = true,
                EmailConfirmed = true,
                CreatedAt = DateTime.UtcNow
            }, IdentityTestCredentials.Password);
            Assert.True(created.Succeeded);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, IdentityApiRoutes.Auth + IdentityApiRoutes.ForgotPasswordSegment)
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { email })
        };
        request.Headers.TryAddWithoutValidation("X-RateLimit-Key", $"outbox-{Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, (await fixture.AnonymousClient.SendAsync(request)).StatusCode);

        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var queued = (await redis.ListRangeAsync(IdentityEmailOutbox.Key))
            .Select(item => JsonSerializer.Deserialize<IdentityEmailMessage>(item.ToString())!)
            .Single(item => item.To == email);
        Assert.Equal("password_reset", queued.Kind);
        Assert.Contains("password reset token", queued.Body);
    }

    // ─── CF-Connecting-IP ───

    [Theory]
    [InlineData("10.42.3.4", "203.0.113.9", "203.0.113.9")]
    [InlineData("10.42.3.4", " 2001:db8::7 ", "2001:db8::7")]
    [InlineData("198.51.100.7", "203.0.113.9", null)]
    [InlineData("10.42.3.4", "203.0.113.9, 198.51.100.1", null)]
    [InlineData("10.42.3.4", "not-an-address", null)]
    [InlineData("10.42.3.4", "203.0.113.9:443", null)]
    [InlineData("10.42.3.4", "0.0.0.0", null)]
    public void Cloudflare_address_is_believed_only_from_a_trusted_proxy(string peer, string header, string? expected)
    {
        var context = Context(peer, edge: "162.158.10.20", header);
        var resolved = CloudflareConnectingIpMiddleware.TryResolve(context, TrustedPodNetwork(), []);
        Assert.Equal(expected, resolved?.ToString());
    }

    [Fact]
    public void Two_cloudflare_headers_are_refused()
    {
        var context = Context("10.42.3.4", "162.158.10.20", "203.0.113.9");
        context.Request.Headers.Append(CloudflareConnectingIpMiddleware.HeaderName, "198.51.100.9");
        Assert.Null(CloudflareConnectingIpMiddleware.TryResolve(context, TrustedPodNetwork(), []));
    }

    [Fact]
    public void Optional_cloudflare_networks_must_contain_the_edge()
    {
        var context = Context("10.42.3.4", edge: "162.158.10.20", "203.0.113.9");
        Assert.Null(CloudflareConnectingIpMiddleware.TryResolve(context, TrustedPodNetwork(),
            [new Microsoft.AspNetCore.HttpOverrides.IPNetwork(IPAddress.Parse("173.245.48.0"), 20)]));
        Assert.Equal("203.0.113.9", CloudflareConnectingIpMiddleware.TryResolve(context, TrustedPodNetwork(),
            [new Microsoft.AspNetCore.HttpOverrides.IPNetwork(IPAddress.Parse("162.158.0.0"), 15)])?.ToString());
    }

    [Fact]
    public async Task Middleware_replaces_the_client_address_used_for_masking_and_location()
    {
        var configuration = TrustedPodNetwork();
        var context = Context("10.42.3.4", edge: "162.158.10.20", "203.0.113.9");
        context.Request.Headers["CF-IPCountry"] = "VN";
        var middleware = new CloudflareConnectingIpMiddleware(_ => Task.CompletedTask, configuration);

        await middleware.InvokeAsync(context);

        Assert.Equal("203.0.113.9", context.Connection.RemoteIpAddress?.ToString());
        Assert.Equal(CloudflareConnectingIpMiddleware.HeaderName, context.Items[CloudflareConnectingIpMiddleware.SourceItem]);
        var described = KnownDeviceRegistry.Describe(context, configuration);
        Assert.StartsWith("203.0.113.", described.MaskedIp);
        Assert.NotNull(described.Location);
    }

    // ─── helpers ───

    private (IdentityEmailOutboxWorker Worker, string Key, IdentityEmailDeliveryStatus Status, IDatabase Redis) CreateWorker(
        EmailProviderOptions options, FakeSender sender)
    {
        var monitor = new StaticOptions(options);
        var status = new IdentityEmailDeliveryStatus(monitor);
        var services = new ServiceCollection();
        services.AddScoped<IEmailSender>(_ => sender);
        var provider = services.BuildServiceProvider();
        var key = $"test:identity-email-outbox:{Guid.NewGuid():N}";
        var multiplexer = fixture.Services.GetRequiredService<IConnectionMultiplexer>();
        var worker = new IdentityEmailOutboxWorker(
            multiplexer,
            provider.GetRequiredService<IServiceScopeFactory>(),
            monitor,
            status,
            Environment("Production"),
            NullLogger<IdentityEmailOutboxWorker>.Instance,
            key);
        return (worker, key, status, multiplexer.GetDatabase());
    }

    private static EmailProviderOptions Cloudflare() => new()
    {
        Enabled = true,
        Provider = EmailProviderOptions.CloudflareProvider,
        AccountId = "account",
        From = "no-reply@example.test",
        ApiKeySecretPath = "email/cloudflare"
    };

    private static IdentityEmailMessage Message(string to) =>
        new(to, "Subject", "Body", "test", Guid.NewGuid(), DateTimeOffset.UtcNow);

    private static IHostEnvironment Environment(string name) => new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = name };

    private static IConfiguration TrustedPodNetwork() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ForwardedHeaders:KnownNetworks:0"] = "10.42.0.0/16" })
        .Build();

    private static DefaultHttpContext Context(string peer, string edge, string header)
    {
        var context = new DefaultHttpContext();
        context.Items[KnownDeviceRegistry.PeerAddressItem] = IPAddress.Parse(peer);
        context.Connection.RemoteIpAddress = IPAddress.Parse(edge);
        context.Request.Headers[CloudflareConnectingIpMiddleware.HeaderName] = header;
        return context;
    }

    private sealed class FakeSender : IEmailSender
    {
        public Exception? Failure { get; set; }
        public List<string> Sent { get; } = [];

        public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
        {
            if (Failure is not null)
                throw Failure;
            Sent.Add(to);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticOptions(EmailProviderOptions value) : IOptionsMonitor<EmailProviderOptions>
    {
        public EmailProviderOptions CurrentValue => value;
        public EmailProviderOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<EmailProviderOptions, string?> listener) => null;
    }
}
