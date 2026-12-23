using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;

namespace Element.Gateway.Tests;

/// <summary>
/// Clients that ask for scientific answers and do not read them. Each answer that waits for its reader keeps memory at
/// science-service, and the per-IP window does not see them: they pile up over the minutes. Real sockets.
/// </summary>
public sealed class SlowReaderTests(KestrelGateway gateway) : IClassFixture<KestrelGateway>
{
    [Fact]
    public async Task OneAddress_HoldsOnlySoManyAnswersOpen_AndTheNextIsToldToWait()
    {
        const string address = "198.51.100.1";
        using var readers = await SlowReaders.OpenAsync(gateway, address, RateLimitPolicy.ScienceAnswersPerIp);
        readers.StatusLines.Should().OnlyContain(line => line == "HTTP/1.1 200 OK");

        using var refused = await GetAsync(gateway, "/api/v2/elements/fe", address);

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(1));
        refused.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        refused.Headers.CacheControl!.NoStore.Should().BeTrue();
        refused.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await refused.Content.ReadAsStringAsync()).Should().Contain("still open");

        // Nobody else notices, and neither does the rest of the API.
        (await StatusAsync(gateway, "/api/v2/elements/fe", "198.51.100.2")).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(gateway, "/api/v1/categories", address)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AClientThatDisappears_FreesItsPlaces()
    {
        const string address = "198.51.100.3";
        using (await SlowReaders.OpenAsync(gateway, address, RateLimitPolicy.ScienceAnswersPerIp))
            (await StatusAsync(gateway, "/api/v2/elements/fe", address)).Should().Be(HttpStatusCode.TooManyRequests);

        await ShouldBeServedSoonAsync(gateway, address);
    }

    [Fact]
    public async Task AClientThatStaysButStopsReading_IsCutOff_AndFreesItsPlaces()
    {
        const string address = "198.51.100.4";
        using var impatient = new KestrelGateway { ScienceSilence = "00:00:03" };
        using var readers = await SlowReaders.OpenAsync(impatient, address, RateLimitPolicy.ScienceAnswersPerIp);
        (await StatusAsync(impatient, "/api/v2/elements/fe", address)).Should().Be(HttpStatusCode.TooManyRequests);

        await ShouldBeServedSoonAsync(impatient, address);
    }

    // Asks twice a second: far below the per-IP window of 60 in 10 seconds.
    private static async Task ShouldBeServedSoonAsync(KestrelGateway gateway, string address)
    {
        var status = HttpStatusCode.TooManyRequests;
        for (var attempt = 0; attempt < 40 && status == HttpStatusCode.TooManyRequests; attempt++)
        {
            await Task.Delay(500);
            status = await StatusAsync(gateway, "/api/v2/elements/fe", address);
        }

        status.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<HttpStatusCode> StatusAsync(KestrelGateway gateway, string path, string address)
    {
        using var response = await GetAsync(gateway, path, address);
        return response.StatusCode;
    }

    private static async Task<HttpResponseMessage> GetAsync(KestrelGateway gateway, string path, string address)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(gateway.Address, path));
        request.Headers.Add("X-Forwarded-For", address); // the peer is loopback, a trusted proxy
        request.Headers.Add("Origin", "https://any-site.example");
        return await client.SendAsync(request);
    }

    /// <summary>Connections that asked, read the first line of the answer and then nothing more.</summary>
    private sealed class SlowReaders : IDisposable
    {
        private readonly List<TcpClient> _connections = [];

        public List<string> StatusLines { get; } = [];

        public static async Task<SlowReaders> OpenAsync(KestrelGateway gateway, string address, int count)
        {
            var readers = new SlowReaders();
            for (var i = 0; i < count; i++)
            {
                var connection = new TcpClient { ReceiveBufferSize = 4096 };
                readers._connections.Add(connection);
                await connection.ConnectAsync(IPAddress.Loopback, gateway.Address.Port);
                var stream = connection.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"GET {KestrelGateway.EndlessPath} HTTP/1.1\r\nHost: gateway\r\nX-Forwarded-For: {address}\r\n\r\n"));
                var first = new byte[64];
                await stream.ReadExactlyAsync(first);
                readers.StatusLines.Add(Encoding.ASCII.GetString(first).Split("\r\n")[0]);
            }

            return readers;
        }

        public void Dispose() => _connections.ForEach(connection => connection.Dispose());
    }
}
