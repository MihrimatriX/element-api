using System.Net;
using System.Net.Sockets;

namespace Element.Science.Http;

/// <summary>What the per-client limit counts. Same rule as ClientIp.ResolveNetwork in gateway-service.</summary>
public static class ClientNetwork
{
    private const int NetworkBytes = 8; // /64

    /// <summary>
    /// The IPv4 address, or the /64 network of an IPv6 address: one subscriber has 2^64 of those and could use a new one
    /// for every request.
    /// </summary>
    public static string Of(IPAddress? address)
    {
        if (address == null)
            return "unknown";

        // An IPv4 client of a dual-stack socket shows up as ::ffff:a.b.c.d. By its first 64 bits all of them would be one client.
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        var network = address.GetAddressBytes();
        network.AsSpan(NetworkBytes).Clear();
        return $"{new IPAddress(network)}/64";
    }
}
