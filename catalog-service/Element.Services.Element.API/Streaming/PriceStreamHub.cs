using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Element.Services.Element.API.Streaming;

/// <summary>
/// Hands every price frame to the live-stream connections open on this replica. A frame is the JSON text of
/// one change, built once and shared by all connections. Nothing is replayed: a connection sees what is
/// published while it is open, and the next simulator tick (all prices) corrects anything it missed.
/// </summary>
public sealed class PriceStreamHub
{
    /// <summary>
    /// Frames one connection may fall behind before its oldest waiting frame is dropped. A newer frame
    /// replaces an older one, so a reader that is slow loses history, not the current price.
    /// </summary>
    public const int FramesBufferedPerConnection = 8;

    private readonly ConcurrentDictionary<long, Channel<string>> _connections = new();
    private readonly Lock _arrivals = new();
    private readonly int _maxConnections;
    private long _lastConnectionId;

    /// <summary>Creates a hub that accepts at most <paramref name="maxConnections"/> connections at a time.</summary>
    public PriceStreamHub(int maxConnections)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConnections);
        _maxConnections = maxConnections;
    }

    /// <summary>Connections open right now; the consumer skips its work while this is zero.</summary>
    public int ConnectionCount => _connections.Count;

    /// <summary>Opens a connection, or returns null when the hub is full.</summary>
    public Subscription? TrySubscribe()
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(FramesBufferedPerConnection)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

        // Counting and adding are one step: connections that arrive at the same instant cannot share the last place.
        lock (_arrivals)
        {
            if (_connections.Count >= _maxConnections)
            {
                return null;
            }

            var id = ++_lastConnectionId;
            _connections[id] = channel;
            return new Subscription(this, id, channel.Reader);
        }
    }

    /// <summary>Queues <paramref name="frame"/> for every open connection without waiting for any of them.</summary>
    public void Publish(string frame)
    {
        foreach (var connection in _connections.Values)
        {
            connection.Writer.TryWrite(frame);
        }
    }

    private void Remove(long id)
    {
        if (_connections.TryRemove(id, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    /// <summary>One open connection's place in the hub; disposing it frees the place.</summary>
    public sealed class Subscription : IDisposable
    {
        private readonly PriceStreamHub _hub;
        private readonly long _id;

        internal Subscription(PriceStreamHub hub, long id, ChannelReader<string> frames)
        {
            _hub = hub;
            _id = id;
            Frames = frames;
        }

        /// <summary>Frames published since this connection opened, oldest first.</summary>
        public ChannelReader<string> Frames { get; }

        /// <summary>Leaves the hub; safe to call more than once.</summary>
        public void Dispose() => _hub.Remove(_id);
    }
}
