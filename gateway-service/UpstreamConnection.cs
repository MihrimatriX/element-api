using System.Net.Sockets;

namespace Element.Gateway;

/// <summary>
/// Opens the TCP connection to a service behind the gateway, name lookup included, or gives up in two seconds.
/// On one Docker network that takes milliseconds. Without the limit a stopped container costs every caller the
/// eight seconds Docker's DNS takes to say that the name is gone, and callers queue behind each other for it.
/// </summary>
public static class UpstreamConnection
{
    /// <summary>How long a service may take to accept a connection.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The size of a socket buffer. Left alone, Linux lets each one grow to megabytes, and an answer whose reader has
    /// stopped waits in two of them. On one Docker network 64 KB costs a few percent of speed at most.
    /// </summary>
    public const int BufferBytes = 64 * 1024;

    /// <summary><see cref="SocketsHttpHandler.ConnectCallback"/> with the limit.</summary>
    public static async ValueTask<Stream> OpenAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
            SendBufferSize = BufferBytes,
            ReceiveBufferSize = BufferBytes,
        };
        try
        {
            // WaitAsync: a name lookup that has reached the operating system does not listen to the token.
            await socket.ConnectAsync(context.DnsEndPoint, limit.Token).AsTask().WaitAsync(limit.Token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            // The answer is 502 either way. This is for whoever reads the log: "connection timed out" names the
            // problem, "a task was canceled" looks like a visitor who left.
            throw new SocketException((int)SocketError.TimedOut);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
