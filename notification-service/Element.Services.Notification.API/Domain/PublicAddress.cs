using System.Net;
using System.Net.Sockets;

namespace Element.Services.Notification.API.Domain;

/// <summary>
/// Which addresses a webhook may be sent to. Customers choose the destination and this service runs inside the
/// platform's network, so without this rule a webhook could reach the databases, the other services or the cloud
/// provider's metadata endpoint (SSRF). The lists follow IANA's special-purpose address registries.
/// </summary>
public static class PublicAddress
{
    private static readonly IPNetwork[] NonPublicIPv4 = Networks(
        "0.0.0.0/8",        // "this network"
        "10.0.0.0/8",       // private
        "100.64.0.0/10",    // carrier-grade NAT
        "127.0.0.0/8",      // loopback
        "169.254.0.0/16",   // link-local, with the cloud metadata endpoints
        "172.16.0.0/12",    // private
        "192.0.0.0/24",     // IETF protocol assignments
        "192.0.2.0/24",     // documentation
        "192.88.99.0/24",   // 6to4 relays
        "192.168.0.0/16",   // private
        "198.18.0.0/15",    // benchmarking
        "198.51.100.0/24",  // documentation
        "203.0.113.0/24",   // documentation
        "224.0.0.0/3");     // multicast, reserved and broadcast

    /// <summary>
    /// The only IPv6 range with public hosts. Loopback, unique local (with AWS's fd00:ec2::254), link-local,
    /// multicast, IPv4-compatible ::a.b.c.d and NAT64 64:ff9b::/96 are all outside it.
    /// </summary>
    private static readonly IPNetwork GlobalIPv6 = IPNetwork.Parse("2000::/3");

    /// <summary>Parts of <see cref="GlobalIPv6"/> that are not public hosts; Teredo and 6to4 carry an IPv4 address inside.</summary>
    private static readonly IPNetwork[] NonPublicIPv6 = Networks(
        "2001::/23",        // IETF protocol assignments, with Teredo 2001::/32
        "2001:db8::/32",    // documentation
        "2002::/16",        // 6to4: 2002:7f00:1:: is 127.0.0.1
        "3fff::/20");       // documentation

    /// <summary>True when <paramref name="address"/> is a public host. An IPv4 address mapped into IPv6 is judged as the IPv4 address.</summary>
    public static bool IsPublic(IPAddress address)
    {
        // Not only a shortcut: IPNetwork.Contains answers wrongly for a mapped address (.NET 10: 2000::/3 "holds" ::ffff:10.0.0.1).
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.AddressFamily == AddressFamily.InterNetwork
            ? !NonPublicIPv4.Any(network => network.Contains(address))
            : GlobalIPv6.Contains(address) && !NonPublicIPv6.Any(network => network.Contains(address));
    }

    private static IPNetwork[] Networks(params string[] networks) => Array.ConvertAll(networks, IPNetwork.Parse);
}
