using System.Net;
using His.Hope.IdentityService.Api.KnownDevices;

namespace His.Hope.IdentityService.Api.Middleware;

/// <summary>
/// Opt-in (ForwardedHeaders:TrustCloudflareConnectingIp, default false). Behind Cloudflare
/// the X-Forwarded-For chain ends at the Cloudflare edge, so ForwardedHeaders resolves the
/// edge address. When enabled and the TCP peer is a trusted proxy/network
/// (ForwardedHeaders:KnownProxies/KnownNetworks), a single, parseable CF-Connecting-IP
/// becomes <see cref="ConnectionInfo.RemoteIpAddress"/>. Everything downstream (rate limits,
/// masked IP, approximate location, risk events, audit) reads that one value.
/// Optional ForwardedHeaders:CloudflareNetworks (CIDRs): when set, the address that
/// X-Forwarded-For resolved must also be a Cloudflare edge address.
/// Runs right after UseForwardedHeaders and before every consumer of the client address.
/// </summary>
public sealed class CloudflareConnectingIpMiddleware(RequestDelegate next, IConfiguration configuration)
{
    public const string EnabledKey = "ForwardedHeaders:TrustCloudflareConnectingIp";
    public const string CloudflareNetworksKey = "ForwardedHeaders:CloudflareNetworks";
    public const string HeaderName = "CF-Connecting-IP";
    public const string SourceItem = "HisHope.ClientAddressSource";

    private readonly Microsoft.AspNetCore.HttpOverrides.IPNetwork[] cloudflareNetworks =
        ParseNetworks(configuration.GetSection(CloudflareNetworksKey).Get<string[]>() ?? []);

    public Task InvokeAsync(HttpContext context)
    {
        if (TryResolve(context, configuration, cloudflareNetworks) is { } client)
        {
            context.Connection.RemoteIpAddress = client;
            context.Items[SourceItem] = HeaderName;
        }
        return next(context);
    }

    /// <summary>The visitor address from CF-Connecting-IP, or null when it must not be believed.</summary>
    public static IPAddress? TryResolve(
        HttpContext context, IConfiguration configuration, IReadOnlyCollection<Microsoft.AspNetCore.HttpOverrides.IPNetwork> cloudflareNetworks)
    {
        var values = context.Request.Headers[HeaderName];
        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
            return null;

        var peer = context.Items.TryGetValue(KnownDeviceRegistry.PeerAddressItem, out var stored) ? stored as IPAddress : null;
        if (!KnownDeviceRegistry.IsTrustedProxy(peer ?? context.Connection.RemoteIpAddress, configuration))
            return null;

        if (cloudflareNetworks.Count > 0)
        {
            var edge = Normalize(context.Connection.RemoteIpAddress);
            if (edge is null || !cloudflareNetworks.Any(network => network.Contains(edge)))
                return null;
        }

        var raw = values[0]!.Trim();
        // Exactly one address: no lists, ports or zone ids.
        if (raw.Length > 45 || raw.Contains(',') || !IPAddress.TryParse(raw, out var client))
            return null;
        if (client.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && client.ScopeId != 0)
            return null;
        if (client.Equals(IPAddress.Any) || client.Equals(IPAddress.IPv6Any) || client.Equals(IPAddress.None))
            return null;
        return Normalize(client);
    }

    private static IPAddress? Normalize(IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;

    private static Microsoft.AspNetCore.HttpOverrides.IPNetwork[] ParseNetworks(IEnumerable<string> values) =>
        values
            .Select(value => value.Split('/', 2, StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length == 2 &&
                IPAddress.TryParse(parts[0], out _) &&
                int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
            .Select(parts => new Microsoft.AspNetCore.HttpOverrides.IPNetwork(
                IPAddress.Parse(parts[0]), int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)))
            .ToArray();
}
