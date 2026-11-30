using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.HostFiltering;

namespace His.Hope.IdentityService.Api.Composition;

/// <summary>
/// Prometheus scrapes each pod at podIP:port, so the Host header is the pod's own address.
/// With a restrictive AllowedHosts list, host filtering answers those scrapes with 400.
/// When <c>HostFiltering:AllowPodAddresses</c> is true, the addresses of this process's own
/// network interfaces are added to the list. A request addressed to the pod IP can only come
/// from inside the cluster network, and the public host names stay exactly as configured.
/// </summary>
public static class PodAddressHostFiltering
{
    public const string ConfigKey = "HostFiltering:AllowPodAddresses";

    public static void AddPodAddressHostFiltering(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue(ConfigKey, false))
            return;
        builder.Services.PostConfigure<HostFilteringOptions>(options =>
            options.AllowedHosts = WithAddresses(options.AllowedHosts, LocalAddresses()));
    }

    /// <summary>
    /// The configured hosts plus each address in Host-header form (a new list: the bound
    /// AllowedHosts is a fixed-size array), unchanged when the list is empty or allows every host.
    /// </summary>
    public static IList<string> WithAddresses(IList<string> configured, IEnumerable<IPAddress> addresses)
    {
        if (configured.Count == 0 || configured.Contains("*"))
            return configured;
        var allowedHosts = new List<string>(configured);
        foreach (var address in addresses)
        {
            if (IPAddress.IsLoopback(address))
                continue;
            var host = address.AddressFamily == AddressFamily.InterNetworkV6
                ? $"[{new IPAddress(address.GetAddressBytes())}]" // drop the scope id
                : address.ToString();
            if (!allowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
                allowedHosts.Add(host);
        }
        return allowedHosts;
    }

    private static IEnumerable<IPAddress> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(item => item.OperationalStatus == OperationalStatus.Up)
                .SelectMany(item => item.GetIPProperties().UnicastAddresses)
                .Select(item => item.Address)
                .Where(address => address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}
