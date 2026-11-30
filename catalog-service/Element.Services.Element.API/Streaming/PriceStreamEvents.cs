using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Element.Services.Element.API.Streaming;

/// <summary>
/// The Server-Sent Events of one live-stream connection: <c>ready</c> once, a <c>prices</c> event per frame,
/// and a <c>ping</c> whenever nothing else was sent for the keep-alive interval.
/// </summary>
public static class PriceStreamEvents
{
    /// <summary>Event name of a price frame.</summary>
    public const string Prices = "prices";

    /// <summary>Event name of the first event of every connection.</summary>
    public const string Ready = "ready";

    /// <summary>Event name sent while nothing changes, so proxies do not close a silent response.</summary>
    public const string Ping = "ping";

    /// <summary>
    /// Proxies close a response that stays silent (YARP after 100 s, Cloudflare after about 100 s). A tick
    /// sends a frame every 15 s anyway; the ping covers a paused simulator and a broker that is down.
    /// </summary>
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(20);

    // How long a browser waits before it connects again after the connection drops.
    private static readonly TimeSpan ReconnectAfter = TimeSpan.FromSeconds(5);

    private const string EmptyData = "{}";

    /// <summary>
    /// Yields the events of one connection until <paramref name="closed"/> is cancelled (the client left or the
    /// host is stopping), then frees the connection's place in the hub. Ends quietly: a closed connection is
    /// not an error.
    /// </summary>
    public static async IAsyncEnumerable<SseItem<string>> ReadAsync(
        PriceStreamHub.Subscription subscription,
        TimeSpan keepAliveInterval,
        [EnumeratorCancellation] CancellationToken closed)
    {
        using var place = subscription;

        // Sent at once: the headers and a first event pass every proxy, so the browser reports the stream
        // open without waiting up to 15 s for the first tick.
        yield return new SseItem<string>(EmptyData, Ready) { ReconnectionInterval = ReconnectAfter };

        while (true)
        {
            string? frame = null;
            var open = true;
            try
            {
                using var keepAlive = CancellationTokenSource.CreateLinkedTokenSource(closed);
                keepAlive.CancelAfter(keepAliveInterval);
                frame = await subscription.Frames.ReadAsync(keepAlive.Token);
            }
            catch (OperationCanceledException)
            {
                // Either the keep-alive interval passed (send a ping) or the connection is over (stop).
                open = !closed.IsCancellationRequested;
            }
            catch (ChannelClosedException)
            {
                open = false;
            }

            if (!open)
            {
                yield break;
            }

            yield return frame is null
                ? new SseItem<string>(EmptyData, Ping)
                : new SseItem<string>(frame, Prices);
        }
    }
}
