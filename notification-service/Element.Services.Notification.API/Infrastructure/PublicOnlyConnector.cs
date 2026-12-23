using System.Net;
using System.Net.Sockets;
using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Infrastructure;

/// <summary>
/// Opens the connections of the webhook client, and only to public addresses. It resolves the host name itself,
/// checks the answer and dials exactly those addresses. A check before the request would leave a gap: the name
/// could resolve to a public address for the check and to a private one for the connection (DNS rebinding).
/// </summary>
/// <param name="resolve">Looks a host name up; DNS in the service.</param>
/// <param name="dial">Opens one TCP connection.</param>
public sealed class PublicOnlyConnector(
    Func<string, CancellationToken, Task<IPAddress[]>> resolve,
    Func<IPEndPoint, CancellationToken, ValueTask<Stream>> dial)
{
    /// <summary>The connector on real DNS and real sockets.</summary>
    public static PublicOnlyConnector Network { get; } = new(Dns.GetHostAddressesAsync, DialAsync);

    /// <summary>
    /// Connects to the first address that answers. Refuses the host when any of its addresses is not public: a
    /// name that mixes both is either a mistake or an attempt.
    /// </summary>
    public async ValueTask<Stream> ConnectAsync(DnsEndPoint destination, CancellationToken ct)
    {
        var addresses = await resolve(destination.Host, ct);
        if (addresses.Length == 0 || !addresses.All(PublicAddress.IsPublic))
        {
            throw new HttpRequestException("Webhook destination must be public.");
        }

        foreach (var address in addresses)
        {
            try
            {
                return await dial(new IPEndPoint(address, destination.Port), ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Try the next resolved address.
            }
        }

        throw new HttpRequestException("Webhook connection failed.");
    }

    private static async ValueTask<Stream> DialAsync(IPEndPoint address, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(address, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
