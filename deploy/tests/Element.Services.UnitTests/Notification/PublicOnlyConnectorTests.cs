using System.Net;
using System.Net.Sockets;
using Element.Services.Notification.API.Infrastructure;

namespace Element.Services.UnitTests.Notification;

/// <summary>The gap between checking a host name and connecting to it, with DNS and the sockets played by the test.</summary>
public class PublicOnlyConnectorTests
{
    private static readonly DnsEndPoint Hook = new("hook.example.test", 8443);
    private readonly List<IPEndPoint> _dialled = [];

    [Fact]
    public async Task ItDialsTheAddressesItChecked_AndResolvesOnlyOnce()
    {
        // DNS rebinding: public when it is checked, private when it is asked again.
        var answers = new Queue<string>(["8.8.8.8", "127.0.0.1"]);
        var connector = Connector(_ => [IPAddress.Parse(answers.Dequeue())]);

        await connector.ConnectAsync(Hook, default);

        Assert.Equal([new IPEndPoint(IPAddress.Parse("8.8.8.8"), 8443)], _dialled);
        Assert.Single(answers);
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("8.8.8.8", "169.254.169.254")] // one private address among public ones
    [InlineData("::ffff:192.168.0.1")]
    [InlineData]                               // a name without addresses
    public async Task AHostThatIsNotPublicThroughout_IsRefusedBeforeAnythingIsDialled(params string[] addresses)
    {
        var connector = Connector(_ => Array.ConvertAll(addresses, IPAddress.Parse));

        await Assert.ThrowsAsync<HttpRequestException>(() => connector.ConnectAsync(Hook, default).AsTask());

        Assert.Empty(_dialled);
    }

    [Fact]
    public async Task ADeadAddress_IsFollowedByTheNextOne()
    {
        var connector = Connector(_ => [IPAddress.Parse("2606:4700:4700::1111"), IPAddress.Parse("1.1.1.1")], dead: "2606:4700:4700::1111");

        await connector.ConnectAsync(Hook, default);

        Assert.Equal(["2606:4700:4700::1111", "1.1.1.1"], _dialled.Select(address => address.Address.ToString()));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Connector(_ => [IPAddress.Parse("1.1.1.1")], dead: "1.1.1.1").ConnectAsync(Hook, default).AsTask());
    }

    [Fact]
    public async Task ACancelledConnection_EndsAsCancelled_NotAsAHostThatDoesNotAnswer()
    {
        using var stopping = new CancellationTokenSource();
        var connector = new PublicOnlyConnector(
            (_, _) => Task.FromResult<IPAddress[]>([IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8")]),
            (address, ct) =>
            {
                _dialled.Add(address);
                stopping.Cancel();
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException();
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connector.ConnectAsync(Hook, stopping.Token).AsTask());

        Assert.Single(_dialled);
    }

    [Fact]
    public async Task ARedirect_IsNotFollowed()
    {
        // A real HTTP exchange with a server that sends every request on to the metadata endpoint.
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var requests = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var connection = await server.AcceptTcpClientAsync();
                Interlocked.Increment(ref requests);
                var stream = connection.GetStream();
                _ = await stream.ReadAsync(new byte[4096]);
                await stream.WriteAsync("HTTP/1.1 307 Temporary Redirect\r\nLocation: http://169.254.169.254/latest/meta-data/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            }
        });
        var hosts = new List<string>();
        var connector = new PublicOnlyConnector(
            (host, _) =>
            {
                hosts.Add(host);
                return Task.FromResult<IPAddress[]>([IPAddress.Parse("8.8.8.8")]);
            },
            async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync((IPEndPoint)server.LocalEndpoint, ct);
                return new NetworkStream(socket, ownsSocket: true);
            });
        using var client = new HttpClient(WebhookDelivery.CustomerHandler(connector));

        using var response = await client.PostAsync("http://hook.example.test/", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal(["hook.example.test"], hosts);
        Assert.Equal(1, requests);
    }

    [Fact]
    public void TheHandler_UsesNoProxy_AndDoesNotDialLongerThanARequestMayTake()
    {
        // A proxy would resolve the name itself, out of reach of the connector.
        using var handler = WebhookDelivery.CustomerHandler(PublicOnlyConnector.Network);

        Assert.False(handler.UseProxy);
        Assert.Equal(TimeSpan.FromSeconds(4), handler.ConnectTimeout);
    }

    private PublicOnlyConnector Connector(Func<string, IPAddress[]> resolve, string? dead = null) => new(
        (host, _) => Task.FromResult(resolve(host)),
        (address, _) =>
        {
            _dialled.Add(address);
            return address.Address.ToString() == dead
                ? throw new SocketException((int)SocketError.HostUnreachable)
                : ValueTask.FromResult(Stream.Null);
        });
}
