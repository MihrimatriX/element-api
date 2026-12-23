using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Element.Gateway.Tests;

/// <summary>
/// What one stalled connection costs. Its data waits in buffers of the gateway and of the kernel, which count as memory of
/// the gateway's container; left alone Linux lets them grow to megabytes, and a few hundred such callers ended the process.
/// Real sockets.
/// </summary>
public sealed class StalledCallerTests
{
    private const int Enough = 600 * 1024;

    [Fact]
    public async Task OfAnAnswerWhoseReaderStops_OnlyALittleMoreIsTakenFromTheService()
    {
        // The reader is quick at first: only then does Linux enlarge the buffers.
        const int read = 16 * 1024 * 1024;
        long given = 0;
        using var service = Serving(async stream =>
        {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 500000000\r\n\r\n"u8.ToArray());
            for (var chunk = new byte[64 * 1024]; ; given += chunk.Length)
                await stream.WriteAsync(chunk);
        });
        using var gateway = new KestrelGateway { ScienceAddress = AddressOf(service) };
        using var client = await ConnectAsync(gateway, "GET /api/v2/elements HTTP/1.1\r\nHost: gateway\r\n\r\n");
        await client.GetStream().ReadExactlyAsync(new byte[read]);

        (await WhenItStandsStillAsync(() => given) - read).Should().BeInRange(1, Enough);
    }

    [Fact]
    public async Task OfABodyNobodyReads_OnlyALittleIsTakenFromTheClient()
    {
        using var service = Serving(_ => Task.Delay(TimeSpan.FromMinutes(5))); // an endless delay would let the connection be collected
        using var gateway = new KestrelGateway { ScienceAddress = AddressOf(service) };
        using var client = await ConnectAsync(gateway, "GET /api/v2/elements HTTP/1.1\r\nHost: gateway\r\nContent-Length: 1000000\r\n\r\n");

        long sent = 0;
        _ = Task.Run(async () =>
        {
            for (var chunk = new byte[4000]; sent < 1_000_000; sent += chunk.Length)
                await client.GetStream().WriteAsync(chunk);
        });

        (await WhenItStandsStillAsync(() => sent)).Should().BeInRange(1, Enough);
    }

    [Fact]
    public async Task HeadersUpToTheLimit_StillFit()
    {
        using var gateway = new KestrelGateway();
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(gateway.Address, "/api/v1/categories"));
        for (var i = 0; i < 4; i++)
            request.Headers.Add($"X-Long-{i}", new string('a', 7600));

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        gateway.Forwarded["X-Long-3"].Should().HaveLength(7600);
    }

    /// <summary>A connection that never finishes its headers never reaches the per-IP limits; only their number bounds them.</summary>
    [Fact]
    public void ConnectionsAreLimitedInNumber()
    {
        using var gateway = new KestrelGateway();

        gateway.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits.MaxConcurrentConnections.Should().Be(3000);
    }

    /// <summary>The count, once it has not moved for a second.</summary>
    private static async Task<long> WhenItStandsStillAsync(Func<long> count)
    {
        long before;
        do
        {
            before = count();
            await Task.Delay(1000);
        }
        while (before == 0 || count() != before);
        return before;
    }

    private static async Task<TcpClient> ConnectAsync(KestrelGateway gateway, string request)
    {
        var client = new TcpClient { ReceiveBufferSize = 64 * 1024, SendBufferSize = 4096 };
        await client.ConnectAsync(IPAddress.Loopback, gateway.Address.Port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request));
        return client;
    }

    /// <summary>A service that takes one connection, reads the first piece of the request and then does this.</summary>
    private static TcpListener Serving(Func<NetworkStream, Task> then)
    {
        var service = new TcpListener(IPAddress.Loopback, 0);
        service.Server.ReceiveBufferSize = 4096; // so that little waits on this side
        service.Server.SendBufferSize = 64 * 1024;
        service.Start();
        _ = Task.Run(async () =>
        {
            using var connection = await service.AcceptTcpClientAsync();
            _ = await connection.GetStream().ReadAsync(new byte[1024]);
            await then(connection.GetStream());
        });
        return service;
    }

    private static string AddressOf(TcpListener service) => $"http://127.0.0.1:{((IPEndPoint)service.LocalEndpoint).Port}";
}
