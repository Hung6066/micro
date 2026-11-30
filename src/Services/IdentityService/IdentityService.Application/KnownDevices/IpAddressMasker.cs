using System.Net;
using System.Net.Sockets;

namespace His.Hope.IdentityService.Application.KnownDevices;

/// <summary>
/// Reduces a client address to its network before it is stored or shown: IPv4 to /24,
/// IPv6 to /48. The full address is never kept for a known device.
/// </summary>
public static class IpAddressMasker
{
    public static string? Mask(IPAddress? address)
    {
        if (address is null)
            return null;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
            return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.0/24";

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            var network = new byte[16];
            Array.Copy(bytes, network, 6);
            return $"{new IPAddress(network)}/48";
        }

        return null;
    }

    public static string? Mask(string? address) =>
        IPAddress.TryParse(address, out var parsed) ? Mask(parsed) : null;
}
