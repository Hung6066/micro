using System.Net;
using System.Security.Cryptography;
using System.Text;
using His.Hope.IdentityService.Api.Composition;
using His.Hope.IdentityService.Application.KnownDevices;
using His.Hope.IdentityService.Domain.Entities;
using His.Hope.IdentityService.Infrastructure.Persistence;
using His.Hope.SharedKernel.Protocol;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace His.Hope.IdentityService.Api.KnownDevices;

/// <summary>What a sign-in looked like from this browser: device name parts, masked IP, location.</summary>
public sealed record KnownDeviceRequestInfo(UserAgentInfo Agent, string? MaskedIp, string? Location);

/// <summary>Result of recording a completed sign-in in the registry.</summary>
public sealed record KnownDeviceSignIn(KnownDevice Device, bool WasTrusted, bool IsNew);

/// <summary>
/// The per-user known-device registry. A browser carries a random 32-byte token in the
/// long-lived HttpOnly cookie <c>hishop_trusted_device</c>; the registry keys rows on the
/// SHA-256 of that token. The legacy single <see cref="User.TrustedDeviceToken"/> is read
/// once: a browser presenting it is moved into the registry and the column is cleared.
/// </summary>
public sealed class KnownDeviceRegistry(IdentityDbContext db, IConfiguration configuration)
{
    public const string CookieName = HisHopeProtocolConstants.Cookies.TrustedDevice;
    public static readonly TimeSpan CookieLifetime = TimeSpan.FromDays(400);

    /// <summary>HttpContext item holding the TCP peer address before forwarded headers are applied.</summary>
    public const string PeerAddressItem = "HisHope.KnownDevices.PeerAddress";

    public UnfamiliarDeviceMode Mode => UnfamiliarDevicePolicy.ResolveMode(configuration);

    public static string? ReadToken(HttpContext context)
    {
        var token = context.Request.Cookies[CookieName]?.Trim();
        return string.IsNullOrWhiteSpace(token) || token.Length > 256 ? null : token;
    }

    public static string? ReadTokenHash(HttpContext context) =>
        ReadToken(context) is { } token ? UnfamiliarDevicePolicy.HashToken(token) : null;

    public Task<KnownDevice?> FindByTokenAsync(Guid userId, string? tokenHash, CancellationToken ct) =>
        tokenHash is null
            ? Task.FromResult<KnownDevice?>(null)
            : db.KnownDevices.SingleOrDefaultAsync(device => device.UserId == userId && device.DeviceTokenHash == tokenHash, ct);

    /// <summary>
    /// True when this browser is a trusted, non-revoked device of the user. A browser that
    /// presents the legacy trusted-device token is migrated into the registry as trusted.
    /// </summary>
    public async Task<bool> IsTrustedAsync(HttpContext context, User user, CancellationToken ct)
    {
        var token = ReadToken(context);
        if (token is null)
            return false;

        var device = await FindByTokenAsync(user.Id, UnfamiliarDevicePolicy.HashToken(token), ct);
        if (device?.IsTrusted == true)
            return true;

        var legacy = user.TrustedDeviceToken?.Trim();
        if (string.IsNullOrWhiteSpace(legacy) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(legacy), Encoding.UTF8.GetBytes(token)))
            return false;

        if (Mode == UnfamiliarDeviceMode.Off)
            return true;

        // One-time migration of the legacy token: the browser that holds it becomes a
        // trusted registry device and the single per-user token is no longer used.
        var now = DateTime.UtcNow;
        if (device is null)
        {
            device = NewDevice(user, UnfamiliarDevicePolicy.HashToken(token), Describe(context, configuration), now);
            db.KnownDevices.Add(device);
        }
        device.TrustedAt ??= now;
        device.RevokedAt = null;
        user.TrustedDeviceToken = null;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Records a completed sign-in: creates the device row on first sight, refreshes its
    /// last-seen data and marks it trusted when the sign-in completed MFA or a device approval.
    /// A forgotten (revoked) device gets a new token, so it starts again as a new device.
    /// </summary>
    public async Task<KnownDeviceSignIn> RecordSignInAsync(HttpContext context, User user, bool trust, CancellationToken ct)
    {
        var token = ReadToken(context);
        var device = await FindByTokenAsync(user.Id, token is null ? null : UnfamiliarDevicePolicy.HashToken(token), ct);
        if (token is null || device?.RevokedAt is not null)
        {
            token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
            device = null;
        }

        var now = DateTime.UtcNow;
        var info = Describe(context, configuration);
        var isNew = device is null;
        var wasTrusted = device?.IsTrusted == true;
        if (device is null)
        {
            device = NewDevice(user, UnfamiliarDevicePolicy.HashToken(token), info, now);
            db.KnownDevices.Add(device);
        }
        device.Browser = info.Agent.Browser;
        device.Os = info.Agent.Os;
        device.DeviceType = info.Agent.DeviceType;
        device.LastSeenAt = now;
        device.LastIpMasked = info.MaskedIp;
        device.LastLocation = info.Location;
        var becomesTrusted = trust && device.TrustedAt is null;
        if (trust)
            device.TrustedAt ??= now;
        await db.SaveChangesAsync(ct);
        if (isNew)
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordKnownDevice("new");
        if (becomesTrusted)
            His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordKnownDevice("trusted");

        AppendCookie(context, token, configuration);
        return new(device, wasTrusted, isNew);
    }

    /// <summary>
    /// Registry bookkeeping for sign-ins outside the OIDC page flow (legacy JSON login, MFA
    /// enrollment): records the device of this browser, queues the new-device notice when
    /// it was not trusted before, and returns the device. Device tracking never decides the
    /// outcome of a sign-in, so a failure is logged and null is returned. Off mode records nothing.
    /// </summary>
    public static async Task<KnownDevice?> TryRecordSignInAsync(HttpContext context, User user, bool trust, CancellationToken ct)
    {
        var services = context.RequestServices;
        var configuration = services.GetRequiredService<IConfiguration>();
        if (UnfamiliarDevicePolicy.ResolveMode(configuration) == UnfamiliarDeviceMode.Off)
            return null;
        var logger = services.GetService<ILogger<KnownDeviceRegistry>>();
        try
        {
            var db = services.GetRequiredService<IdentityDbContext>();
            var signIn = await new KnownDeviceRegistry(db, configuration).RecordSignInAsync(context, user, trust, ct);
            if (!signIn.WasTrusted)
            {
                try
                {
                    await NewDeviceSignInNotifier.EnqueueAsync(
                        context, db,
                        services.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>().GetDatabase(),
                        configuration,
                        services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
                        user, signIn.Device, ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger?.LogWarning(exception, "New sign-in notification could not be queued for {UserId}.", user.Id);
                }
            }
            return signIn.Device;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger?.LogWarning(exception, "Known device could not be recorded for {UserId}.", user.Id);
            return null;
        }
    }

    /// <summary>Marks an existing device of the user trusted (MFA was just completed on it).</summary>
    public static async Task<KnownDevice?> TrustExistingAsync(HttpContext context, Guid userId, Guid deviceId, CancellationToken ct)
    {
        var services = context.RequestServices;
        try
        {
            var db = services.GetRequiredService<IdentityDbContext>();
            var device = await db.KnownDevices.SingleOrDefaultAsync(
                item => item.Id == deviceId && item.UserId == userId && item.RevokedAt == null, ct);
            if (device is null)
                return null;
            var becomesTrusted = device.TrustedAt is null;
            device.TrustedAt ??= DateTime.UtcNow;
            device.LastSeenAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            if (becomesTrusted)
                His.Hope.IdentityService.Api.Metrics.IdentitySignInMetrics.RecordKnownDevice("trusted");
            return device;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            services.GetService<ILogger<KnownDeviceRegistry>>()?.LogWarning(exception, "Known device {DeviceId} could not be updated.", deviceId);
            return null;
        }
    }

    public static KnownDeviceRequestInfo Describe(HttpContext context, IConfiguration configuration)
    {
        var agent = UserAgentParser.Parse(context.Request.Headers.UserAgent.ToString());
        var client = context.Connection.RemoteIpAddress;
        var peer = context.Items.TryGetValue(PeerAddressItem, out var value) ? value as IPAddress : null;
        var resolver = context.RequestServices?.GetService<IApproximateLocationResolver>()
            ?? new CloudflareApproximateLocationResolver();
        string? location = null;
        try
        {
            location = resolver.Resolve(new ApproximateLocationLookup(
                client,
                IsTrustedProxy(peer, configuration),
                context.Request.Headers["CF-IPCountry"].FirstOrDefault(),
                context.Request.Headers["CF-Region"].FirstOrDefault(),
                context.Request.Headers["CF-IPCity"].FirstOrDefault()));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            context.RequestServices?.GetService<ILogger<KnownDeviceRegistry>>()?
                .LogWarning(exception, "Approximate sign-in location could not be resolved.");
        }

        return new(agent, IpAddressMasker.Mask(client), location);
    }

    /// <summary>
    /// The request reached the service through a proxy listed in
    /// ForwardedHeaders:KnownNetworks/KnownProxies, the same trust that resolves the client IP.
    /// </summary>
    public static bool IsTrustedProxy(IPAddress? peer, IConfiguration configuration)
    {
        if (peer is null)
            return false;
        if (peer.IsIPv4MappedToIPv6)
            peer = peer.MapToIPv4();

        foreach (var proxy in configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
        {
            if (IPAddress.TryParse(proxy.Trim(), out var known) &&
                (known.IsIPv4MappedToIPv6 ? known.MapToIPv4() : known).Equals(peer))
                return true;
        }

        foreach (var network in configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
        {
            var parts = network.Split('/', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 &&
                IPAddress.TryParse(parts[0], out var prefix) &&
                int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length) &&
                new Microsoft.AspNetCore.HttpOverrides.IPNetwork(prefix, length).Contains(peer))
                return true;
        }

        return false;
    }

    private static KnownDevice NewDevice(User user, string tokenHash, KnownDeviceRequestInfo info, DateTime now) => new()
    {
        UserId = user.Id,
        DeviceTokenHash = tokenHash,
        Name = Truncate(UserAgentParser.DefaultName(info.Agent, user.PreferredLanguage), KnownDevice.NameMaxLength),
        Browser = info.Agent.Browser,
        Os = info.Agent.Os,
        DeviceType = info.Agent.DeviceType,
        FirstSeenAt = now,
        LastSeenAt = now,
        LastIpMasked = info.MaskedIp,
        LastLocation = info.Location
    };

    private static void AppendCookie(HttpContext context, string token, IConfiguration configuration) =>
        context.Response.Cookies.Append(CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Domain = BffHelpers.CookieDomain(configuration),
            Path = "/",
            MaxAge = CookieLifetime,
            IsEssential = true
        });

    private static string Truncate(string value, int length) => value.Length > length ? value[..length] : value;
}
