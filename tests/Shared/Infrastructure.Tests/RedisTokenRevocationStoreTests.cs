using FluentAssertions;
using His.Hope.AspNetCore.Authentication.Revocation;
using His.Hope.Infrastructure.Caching;
using His.Hope.Infrastructure.Security;
using His.Hope.SharedKernel.Protocol;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.Infrastructure.Tests;

/// <summary>
/// Writer/reader contract of the platform revocation keys against a real Redis: what the shared
/// token blacklist (as IdentityService registers it) and the known-device sign-out write is what
/// <see cref="RedisTokenRevocationStore"/> reads.
/// </summary>
[Collection("shared-redis")]
public sealed class RedisTokenRevocationStoreTests(RedisTestFixture fixture)
{
    private const string IdentityPrefix = "project-micro:svc-identity:production:";
    private const string ReaderPrefix = "project-micro:svc-patient:production:";

    [Fact]
    public async Task Reads_what_IdentityService_writes_in_one_script()
    {
        var userId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var jti = Guid.NewGuid().ToString("N");
        var blacklist = IdentityServiceBlacklist(IdentityPrefix);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        await blacklist.RevokeAsync(jti, TimeSpan.FromMinutes(5));
        await blacklist.RevokeAllUserTokensAsync(userId.ToString());
        await blacklist.RevokeDeviceTokensAsync(deviceId.ToString());

        var store = Store(fixture.Connection, identityPrefix: IdentityPrefix);
        var state = await store.ReadAsync(new TokenRevocationQuery(userId.ToString(), jti, deviceId), CancellationToken.None);

        state.TokenIdRevoked.Should().BeTrue();
        state.UserTokensRevokedAt.Should().BeAfter(before).And.BeBefore(DateTimeOffset.UtcNow.AddSeconds(1));
        state.DeviceTokensRevokedAt.Should().BeAfter(before);
    }

    [Fact]
    public async Task Known_device_signed_out_marker_is_read_and_the_later_device_time_wins()
    {
        var deviceId = Guid.NewGuid();
        var signedOutAt = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds();
        var identityRedis = RedisConnectionFactory.ApplyKeyPrefix(fixture.Connection, Config(IdentityPrefix));
        await identityRedis.GetDatabase().StringSetAsync(
            IdentityRevocationKeys.KnownDeviceSignedOutKey(deviceId), signedOutAt.ToString(), TimeSpan.FromMinutes(5));
        await IdentityServiceBlacklist(IdentityPrefix).RevokeDeviceTokensAsync(deviceId.ToString());

        var state = await Store(fixture.Connection, identityPrefix: IdentityPrefix)
            .ReadAsync(new TokenRevocationQuery(null, null, deviceId), CancellationToken.None);

        state.DeviceTokensRevokedAt.Should().Be(DateTimeOffset.FromUnixTimeSeconds(signedOutAt));
        (await fixture.Connection.GetDatabase().KeyExistsAsync(
            $"{IdentityPrefix}hishop:known-device:signed-out:{deviceId:N}")).Should().BeTrue();
    }

    [Fact]
    public async Task Unknown_token_has_no_revocation_state()
    {
        var state = await Store(fixture.Connection, identityPrefix: IdentityPrefix).ReadAsync(
            new TokenRevocationQuery(Guid.NewGuid().ToString(), "never-revoked", Guid.NewGuid()), CancellationToken.None);

        state.Should().Be(TokenRevocationState.None);
    }

    [Fact]
    public async Task Absolute_keys_bypass_the_reader_services_own_key_prefix()
    {
        var userId = Guid.NewGuid();
        await IdentityServiceBlacklist(IdentityPrefix).RevokeAllUserTokensAsync(userId.ToString());
        var readerRedis = RedisConnectionFactory.ApplyKeyPrefix(fixture.Connection, Config(ReaderPrefix));

        var state = await Store(readerRedis, identityPrefix: IdentityPrefix, ownPrefix: ReaderPrefix)
            .ReadAsync(new TokenRevocationQuery(userId.ToString(), null, null), CancellationToken.None);

        state.UserTokensRevokedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Identity_prefix_defaults_to_the_services_own_Redis_key_prefix()
    {
        var userId = Guid.NewGuid();
        await IdentityServiceBlacklist(IdentityPrefix).RevokeAllUserTokensAsync(userId.ToString());
        var identityRedis = RedisConnectionFactory.ApplyKeyPrefix(fixture.Connection, Config(IdentityPrefix));

        var state = await Store(identityRedis, identityPrefix: null, ownPrefix: IdentityPrefix)
            .ReadAsync(new TokenRevocationQuery(userId.ToString(), null, null), CancellationToken.None);

        state.UserTokensRevokedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Redis_user_scoped_to_its_own_prefix_cannot_read_and_a_read_grant_fixes_it()
    {
        var userId = Guid.NewGuid();
        await IdentityServiceBlacklist(IdentityPrefix).RevokeAllUserTokensAsync(userId.ToString());
        var endpoint = fixture.Connection.GetEndPoints().Single();
        var server = fixture.Connection.GetServer(endpoint);
        var user = $"reader-{Guid.NewGuid():N}";
        const string password = "test-password-for-scoped-reader";
        // Same rule shape as Openship's per-service Redis bindings.
        var rules = new List<object> { user, "reset", "on", $">{password}", $"~{ReaderPrefix}*", "+@read", "+@write",
            "+@keyspace", "+@string", "+@hash", "+@scripting", "+@connection", "+@fast", "-@dangerous", "-@admin", "+ping", "+info" };
        await server.ExecuteAsync("ACL", ["SETUSER", .. rules]);
        var query = new TokenRevocationQuery(userId.ToString(), null, null);
        try
        {
            await using (var scoped = await ConnectAsUserAsync(endpoint, user, password))
            {
                var denied = () => Store(scoped, identityPrefix: IdentityPrefix, ownPrefix: ReaderPrefix)
                    .ReadAsync(query, CancellationToken.None);
                await denied.Should().ThrowAsync<RedisServerException>();
            }

            await server.ExecuteAsync("ACL", "SETUSER", user, $"%R~{IdentityPrefix}*");
            await using (var granted = await ConnectAsUserAsync(endpoint, user, password))
            {
                var state = await Store(granted, identityPrefix: IdentityPrefix, ownPrefix: ReaderPrefix)
                    .ReadAsync(query, CancellationToken.None);
                state.UserTokensRevokedAt.Should().NotBeNull();
            }
        }
        finally
        {
            await server.ExecuteAsync("ACL", "DELUSER", user);
        }
    }

    [Fact]
    public void Physical_keys_match_the_documented_formats()
    {
        var device = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
        var keys = RedisTokenRevocationStore.BuildKeys(new TokenRevocationQuery("user-1", "jti-1", device), "p:");

        keys.TokenId.Should().Be("p:HisHope:identity-service:HisHope:token_blacklist:jti-1");
        keys.User.Should().Be("p:HisHope:identity-service:HisHope:user_revocation:user-1");
        keys.Device.Should().Be("p:HisHope:identity-service:HisHope:device_revocation:0a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d");
        keys.KnownDeviceMarker.Should().Be("p:hishop:known-device:signed-out:0a1b2c3d4e5f4a6b8c7d9e0f1a2b3c4d");
    }

    private ITokenBlacklistService IdentityServiceBlacklist(string identityPrefix)
    {
        // The same IDistributedCache registration AddHisHopeEnterpriseInfrastructure makes for
        // IdentityService ("identity-service" with its Redis:KeyPrefix).
        var services = new ServiceCollection();
        services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = fixture.ConnectionString;
            options.InstanceName = IdentityRevocationKeys.DistributedCacheInstanceName(
                identityPrefix, IdentityRevocationKeys.IdentityServiceName);
        });
        var cache = services.BuildServiceProvider().GetRequiredService<IDistributedCache>();
        return new TokenBlacklistService(cache, NullLogger<TokenBlacklistService>.Instance);
    }

    private static RedisTokenRevocationStore Store(IConnectionMultiplexer redis, string? identityPrefix, string ownPrefix = "")
    {
        var services = new ServiceCollection().AddSingleton(redis).BuildServiceProvider();
        return new RedisTokenRevocationStore(
            services,
            Config(ownPrefix),
            new StaticOptions(new TokenRevocationOptions { Enabled = true, IdentityRedisKeyPrefix = identityPrefix }));
    }

    private static IConfiguration Config(string prefix) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Redis:KeyPrefix"] = prefix })
        .Build();

    private static async Task<ConnectionMultiplexer> ConnectAsUserAsync(System.Net.EndPoint endpoint, string user, string password)
    {
        var options = new ConfigurationOptions { User = user, Password = password, AbortOnConnectFail = false };
        options.EndPoints.Add(endpoint);
        return await ConnectionMultiplexer.ConnectAsync(options);
    }

    private sealed class StaticOptions(TokenRevocationOptions value) : IOptionsMonitor<TokenRevocationOptions>
    {
        public TokenRevocationOptions CurrentValue => value;
        public TokenRevocationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<TokenRevocationOptions, string?> listener) => null;
    }
}
