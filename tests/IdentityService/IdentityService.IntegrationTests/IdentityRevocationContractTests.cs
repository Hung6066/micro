using System.Reflection;
using System.Security.Claims;
using His.Hope.AspNetCore.Authentication.Revocation;
using His.Hope.IdentityService.Api.KnownDevices;
using His.Hope.IdentityService.Infrastructure.Services;
using His.Hope.SharedKernel.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Xunit;

namespace His.Hope.IdentityService.IntegrationTests;

/// <summary>
/// Writer/reader contract of platform-wide token revocation: what IdentityService writes when it
/// ends sessions (UserSessionRevocation.RevokeAllAsync, known-device sign-out) is exactly what the
/// shared revocation check of the other services reads (ITokenRevocationStore over Redis).
/// </summary>
[Collection("IdentityServiceIntegration")]
public sealed class IdentityRevocationContractTests(IdentityServiceTestFixture fixture)
{
    [Fact]
    public async Task RevokeAll_sets_the_user_revocation_the_shared_check_reads_and_drops_the_security_version()
    {
        var userId = Guid.NewGuid();
        var redis = fixture.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        await redis.StringSetAsync(IdentityRevocationKeys.SecurityVersionKey(userId), "stamp", TimeSpan.FromMinutes(1));
        var issuedBefore = DateTimeOffset.UtcNow.AddSeconds(-2).ToUnixTimeSeconds();

        await using (var scope = fixture.Services.CreateAsyncScope())
            await RevokeAllAsync(scope.ServiceProvider, userId);

        var state = await Store().ReadAsync(new TokenRevocationQuery(userId.ToString(), null, null), CancellationToken.None);
        Assert.NotNull(state.UserTokensRevokedAt);
        Assert.True(state.UserTokensRevokedAt!.Value.ToUnixTimeSeconds() >= issuedBefore);
        Assert.False(await redis.KeyExistsAsync(IdentityRevocationKeys.SecurityVersionKey(userId)));

        var validator = Validator();
        var oldToken = await validator.CheckAsync(Principal(userId, issuedBefore));
        var newToken = await validator.CheckAsync(Principal(userId, DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeSeconds()));
        Assert.Equal(TokenRevocationDecision.Reject(TokenRevocationReasons.User), oldToken);
        Assert.False(newToken.Rejected);
    }

    [Fact]
    public async Task Device_sign_out_sets_the_device_revocation_the_shared_check_reads()
    {
        var userId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var issuedBefore = DateTimeOffset.UtcNow.AddSeconds(-2).ToUnixTimeSeconds();

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            await KnownDeviceSessions.SignOutDeviceAsync(
                services.GetRequiredService<IConnectionMultiplexer>().GetDatabase(),
                services.GetRequiredService<IUserSessionTracker>(),
                refreshTokens: null, protector: null, userId, deviceId, CancellationToken.None,
                services.GetRequiredService<His.Hope.Infrastructure.Security.ITokenBlacklistService>());
        }

        var state = await Store().ReadAsync(new TokenRevocationQuery(null, null, deviceId), CancellationToken.None);
        Assert.NotNull(state.DeviceTokensRevokedAt);
        Assert.True(state.DeviceTokensRevokedAt!.Value.ToUnixTimeSeconds() >= issuedBefore);

        var decision = await Validator().CheckAsync(Principal(userId, issuedBefore, deviceId));
        Assert.Equal(TokenRevocationDecision.Reject(TokenRevocationReasons.Device), decision);
        var otherDevice = await Validator().CheckAsync(Principal(userId, issuedBefore, Guid.NewGuid()));
        Assert.False(otherDevice.Rejected);
    }

    [Fact]
    public async Task Revoked_jti_is_read_by_the_shared_check()
    {
        var jti = Guid.NewGuid().ToString("N");
        await fixture.Services.GetRequiredService<His.Hope.Infrastructure.Security.ITokenBlacklistService>()
            .RevokeAsync(jti, TimeSpan.FromMinutes(5));

        var state = await Store().ReadAsync(new TokenRevocationQuery(null, jti, null), CancellationToken.None);

        Assert.True(state.TokenIdRevoked);
    }

    private static async Task RevokeAllAsync(IServiceProvider services, Guid userId)
    {
        var type = typeof(KnownDeviceSessions).Assembly.GetType("His.Hope.IdentityService.Api.Services.UserSessionRevocation", throwOnError: true)!;
        var method = type.GetMethod("RevokeAllAsync", BindingFlags.Public | BindingFlags.Static)!;
        await (Task)method.Invoke(null, [services, userId, CancellationToken.None, "contract_test"])!;
    }

    // The store IdentityService itself registers (service platform); the identity prefix defaults
    // to its own Redis:KeyPrefix.
    private ITokenRevocationStore Store() => fixture.Services.GetRequiredService<ITokenRevocationStore>();

    private TokenRevocationValidator Validator()
    {
        var services = new ServiceCollection().AddSingleton(Store()).BuildServiceProvider();
        return new TokenRevocationValidator(
            new StaticOptions(new TokenRevocationOptions { Enabled = true, CacheSeconds = 0 }),
            services,
            NullLogger<TokenRevocationValidator>.Instance);
    }

    private static ClaimsPrincipal Principal(Guid userId, long issuedAt, Guid? deviceId = null)
    {
        var claims = new List<Claim>
        {
            new("sub", userId.ToString()),
            new("jti", Guid.NewGuid().ToString("N")),
            new("iat", issuedAt.ToString(System.Globalization.CultureInfo.InvariantCulture))
        };
        if (deviceId is { } device)
            claims.Add(new Claim(IdentityRevocationKeys.KnownDeviceClaim, device.ToString()));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private sealed class StaticOptions(TokenRevocationOptions value) : IOptionsMonitor<TokenRevocationOptions>
    {
        public TokenRevocationOptions CurrentValue => value;
        public TokenRevocationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<TokenRevocationOptions, string?> listener) => null;
    }
}
