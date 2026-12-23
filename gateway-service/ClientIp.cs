using System.Net;
using System.Net.Sockets;

namespace Element.Gateway;

/// <summary>
/// Client IP for rate limiting. Trust X-Forwarded-For only when the peer is a
/// reverse proxy we expect: loopback (host Caddy → 127.0.0.1) or listed /
/// Docker-private peers (in-compose Caddy). Direct public clients cannot spoof past this.
/// </summary>
public static class ClientIp
{
    private const string ForwardedForHeader = "X-Forwarded-For";
    private const string TrustedProxyCidrsVariable = "TRUSTED_PROXY_CIDRS";
    private const string Unknown = "unknown";

    /// <summary>
    /// What a per-IP limit counts: the client's IPv4 address, or its /64 network for IPv6, where one subscriber
    /// has 2^64 addresses and could use a new one for every request.
    /// </summary>
    public static string ResolveNetwork(HttpContext context)
    {
        var address = ResolveAddress(context);
        if (address?.AddressFamily != AddressFamily.InterNetworkV6)
            return address?.ToString() ?? Unknown;

        var network = address.GetAddressBytes();
        network.AsSpan(8).Clear();
        return $"{new IPAddress(network)}/64";
    }

    /// <summary>
    /// When <c>TRUSTED_PROXY_CIDRS</c> is set (comma-separated CIDRs), only those
    /// peers plus loopback are trusted. When empty/unset, RFC1918 + link-local
    /// (current Docker Compose / localhost default).
    /// </summary>
    public static bool IsTrustedProxy(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;

        address = Unmap(address);
        var configured = ReadTrustedNetworks();
        return configured.Count == 0
            ? IsPrivateOrLinkLocal(address)
            : configured.Any(network => network.Contains(address));
    }

    /// <summary>
    /// The networks in <c>TRUSTED_PROXY_CIDRS</c>; empty when it is not set. Program.cs calls this once so that a
    /// typing error stops the gateway at startup and not every request that comes after it.
    /// </summary>
    public static IReadOnlyList<IPNetwork> ReadTrustedNetworks()
    {
        var configured = Environment.GetEnvironmentVariable(TrustedProxyCidrsVariable) ?? "";
        var networks = new List<IPNetwork>();
        foreach (var cidr in configured.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!IPNetwork.TryParse(cidr, out var network))
                throw new InvalidOperationException(
                    $"{TrustedProxyCidrsVariable} is a comma-separated list of networks like 172.16.0.0/12; '{cidr}' is not one.");
            networks.Add(network);
        }

        return networks;
    }

    /// <summary>
    /// The address of the real client: starting at the TCP peer, each trusted proxy is asked who it got the
    /// request from. Every proxy appends that address on the right of X-Forwarded-For, so the list is read from
    /// the right and the first address that is not a trusted proxy is the client. What stands further left is
    /// what that client claims about itself, and decides nothing.
    /// </summary>
    private static IPAddress? ResolveAddress(HttpContext context)
    {
        // Several X-Forwarded-For lines are one list, in order.
        var hops = string.Join(',', context.Request.Headers[ForwardedForHeader].ToArray())
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // No peer address means there is no TCP connection (the in-memory test server); it is trusted like loopback.
        var client = context.Connection.RemoteIpAddress is { } peer ? Unmap(peer) : null;
        for (var i = hops.Length - 1; i >= 0 && (client is null || IsTrustedProxy(client)); i--)
        {
            // Accepts "address" and "address:port". Not an address: no proxy of ours wrote it, so stop here.
            if (!IPEndPoint.TryParse(hops[i], out var hop))
                break;
            client = Unmap(hop.Address);
        }

        return client;
    }

    // An IPv4 client of a dual-stack socket shows up as ::ffff:a.b.c.d; it is the same client.
    private static IPAddress Unmap(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool IsPrivateOrLinkLocal(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var octets = address.GetAddressBytes();
            return octets[0] switch
            {
                10 => true,                            // 10.0.0.0/8
                172 => octets[1] is >= 16 and <= 31,   // 172.16.0.0/12
                192 => octets[1] == 168,               // 192.168.0.0/16
                169 => octets[1] == 254,               // 169.254.0.0/16 link-local
                _ => false,
            };
        }

        // fc00::/7 are the IPv6 unique local addresses, the counterpart of RFC1918.
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
    }
}
