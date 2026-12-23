using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Connections.Features;

namespace Element.Science.Http;

/// <summary>
/// Sees an answer through to its reader. For the server it is finished when the kernel has accepted it, but the kernel holds
/// it until the reader takes it, even after the connection is closed, and that is memory of this container too: a few thousand
/// readers that never read a 30 KB answer would end the process. Only Linux tells what is left; elsewhere this does nothing.
/// </summary>
public static class Delivery
{
    /// <summary>
    /// So much may be on its way when a connection goes on. The number of connections is limited, and an ordinary reader's
    /// next request must not wait for the confirmation of this answer.
    /// </summary>
    private const int Little = 4096;

    private static readonly LingerOption DropTheRest = new(enable: true, seconds: 0);
    private static readonly LingerOption SendTheRest = new(enable: false, seconds: 0);

    /// <summary>From here until everything has arrived, closing the connection throws away what is left of the answer.</summary>
    public static void Begin(HttpContext context) => OnClose(SocketOf(context), DropTheRest);

    /// <summary>
    /// Returns when the answer has arrived, so that the request counts as open until then. A reader that needs longer than
    /// <paramref name="atMost"/> is disconnected.
    /// </summary>
    public static async Task CompleteAsync(HttpContext context, TimeSpan atMost)
    {
        // An aborted request has nobody to deliver to: its connection is closing, and Begin has seen to what is left.
        if (SocketOf(context) is not { } socket || context.RequestAborted.IsCancellationRequested)
            return;

        // Without the end of the answer the reader would wait for the server and the server for the reader.
        await context.Response.CompleteAsync();
        // By now this header says so whenever the connection ends with this answer, whoever wanted that.
        var isLast = context.Response.Headers.Connection.ToString().Contains("close", StringComparison.OrdinalIgnoreCase);
        var enough = isLast ? 0 : Little;
        var watch = Stopwatch.StartNew();
        int left;
        while ((left = Unconfirmed(socket)) > enough)
        {
            if (watch.Elapsed > atMost)
            {
                context.Abort();
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(watch.Elapsed.TotalMilliseconds / 4, 1, 100)));
        }

        if (left == 0)
            OnClose(socket, SendTheRest);
    }

    private static Socket? SocketOf(HttpContext context) =>
        OperatingSystem.IsLinux() ? context.Features.Get<IConnectionSocketFeature>()?.Socket : null;

    private static void OnClose(Socket? socket, LingerOption option)
    {
        try
        {
            socket?.LingerState = option;
        }
        catch (Exception error) when (error is ObjectDisposedException or SocketException)
        {
            // the connection is gone already
        }
    }

    // Bytes the other side has not confirmed; 0 when it is gone.
    private static int Unconfirmed(Socket socket)
    {
        const int tcp = 6, information = 11, closed = 7; // IPPROTO_TCP, TCP_INFO (its first byte is the state), TCP_CLOSE
        const nuint sendQueue = 0x5411; // SIOCOUTQ
        try
        {
            Span<byte> state = stackalloc byte[1];
            socket.GetRawSocketOption(tcp, information, state);
            return state[0] != closed && ioctl(socket.SafeHandle, sendQueue, out var bytes) == 0 ? bytes : 0;
        }
        catch (Exception error) when (error is ObjectDisposedException or SocketException)
        {
            return 0;
        }
    }

    [DllImport("libc")]
    private static extern int ioctl(SafeSocketHandle socket, nuint request, out int value);
}
