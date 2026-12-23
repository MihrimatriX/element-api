using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Element.Science.Http;
using FluentAssertions;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Element.Science.Tests;

/// <summary>
/// More, larger or slower requests than the service can carry: it refuses some with a 503 and keeps answering the others and
/// /health. Slow readers are real sockets that stop reading, so these tests need Kestrel.
/// </summary>
public sealed class OverloadTests
{
    private const string Compounds = "/api/v2/compounds?view=full&pageSize=250"; // 1.6 MB
    private const string Elements = "/api/v2/elements?view=full&pageSize=250"; // 1 MB
    private const string Small = "/api/v2/elements/fe";
    private const int MegaByte = 1024 * 1024;

    [Fact]
    public async Task Readers_of_the_same_answer_share_its_memory()
    {
        using var host = new KestrelHost { Capacity = new() { AnswerBytes = 2 * MegaByte } }; // room for one
        var readers = new List<SlowReader>();
        try
        {
            for (var i = 0; i < 10; i++)
                readers.Add(await SlowReader.Open(host.Address, Compounds));

            readers.Should().OnlyContain(reader => reader.Status == 200);
        }
        finally
        {
            readers.ForEach(reader => reader.Dispose());
        }
    }

    [Fact]
    public async Task When_slow_readers_hold_all_the_memory_only_another_large_answer_is_refused()
    {
        using var host = new KestrelHost { Capacity = new() { AnswerBytes = 2 * MegaByte } };
        using var client = new HttpClient { BaseAddress = host.Address };
        using (await SlowReader.Open(host.Address, Compounds))
        {
            await ExpectBusy(client, Elements);
            (await client.GetAsync(Small)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync(Compounds)).StatusCode.Should().Be(HttpStatusCode.OK, "it is the one that is in memory");
        }

        await Eventually(async () => (await client.GetAsync(Elements)).StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task When_every_place_is_taken_new_requests_are_refused_but_health_is_not()
    {
        using var host = new KestrelHost { Capacity = new() { OpenRequests = 3 } };
        using var client = new HttpClient { BaseAddress = host.Address };
        using (await SlowReader.Open(host.Address, Compounds))
        using (await SlowReader.Open(host.Address, Compounds))
        using (await SlowReader.Open(host.Address, Elements))
        {
            await ExpectBusy(client, Small);
            await ExpectBusy(client, "/api/v2/nothing");
            foreach (var path in new[] { "/health", "/health/live", "/health/ready" })
                (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.OK, path);
        }

        await Eventually(async () => (await client.GetAsync(Small)).StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_network_stack_does_not_take_a_whole_answer_off_the_books()
    {
        // What the operating system has accepted counts as sent. Without a limit it accepts megabytes for each connection,
        // holds them for a reader that has stopped, and the place is free for the next one.
        using var host = new KestrelHost { Capacity = new() { OpenRequests = 1 } };
        using var client = new HttpClient { BaseAddress = host.Address };
        using (await SlowReader.Open(host.Address, "/api/v2/compounds?view=full&pageSize=50")) // 0.4 MB
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await ExpectBusy(client, Small);
        }
    }

    [LinuxTheory]
    [InlineData(0)]
    [InlineData(MegaByte)] // Kestrel stops listening when it has enough of a body, and does not hear that the caller is gone
    public async Task A_small_answer_is_open_too_until_its_reader_has_it(int body)
    {
        // 30 KB fit into the send buffer. If the place were free then, readers that never read could fill the memory with them.
        using var host = new KestrelHost { Capacity = new() { OpenRequests = 1 } };
        using var client = new HttpClient { BaseAddress = host.Address };
        using (await SlowReader.Open(host.Address, "/api/v2/elements?pageSize=45", body: body))
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await ExpectBusy(client, Small);
        }

        await Eventually(async () => (await client.GetAsync(Small)).StatusCode == HttpStatusCode.OK);
    }

    [LinuxTheory]
    [InlineData("HTTP/1.1", true)]
    [InlineData("HTTP/1.0", false)] // the older version closes without being asked
    public async Task Even_a_few_kilobytes_when_the_connection_ends_with_them(string version, bool asksToClose)
    {
        // Nothing counts a closed connection, and the kernel keeps it until the last byte has been read.
        using var host = new KestrelHost { Capacity = new() { OpenRequests = 1 } };
        using var client = new HttpClient { BaseAddress = host.Address };
        using (await SlowReader.Open(host.Address, "/api/v2/elements?pageSize=5", asksToClose: asksToClose, version: version)) // 3 KB
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await ExpectBusy(client, Small);
        }

        await Eventually(async () => (await client.GetAsync(Small)).StatusCode == HttpStatusCode.OK);
    }

    [LinuxTheory]
    [InlineData("/api/v2/elements?pageSize=5")] // the request is over when the caller leaves
    [InlineData(Compounds)] // it is not
    public async Task A_caller_who_closes_their_side_leaves_nothing_behind(string path)
    {
        // Kestrel then drops the connection, whatever is still to be sent. The kernel would go on trying for minutes.
        using var host = new KestrelHost();
        using var reader = await SlowReader.Open(host.Address, path);

        reader.CloseSending();
        await Task.Delay(TimeSpan.FromSeconds(1));

        await FluentActions.Awaiting(reader.ReadToEnd).Should().ThrowAsync<SocketException>("the rest is thrown away and the connection reset");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_caller_who_leaves_early_is_not_an_error(bool closesOnlyTheirSide)
    {
        // Everybody who closes a page while it loads does this. The log is for what the service did wrong.
        using var host = new KestrelHost { Capacity = new() { OpenRequests = 1 } };
        using var client = new HttpClient { BaseAddress = host.Address };
        using (var reader = await SlowReader.Open(host.Address, Compounds))
        {
            if (closesOnlyTheirSide)
                reader.CloseSending();
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        await Eventually(async () => (await client.GetAsync(Small)).StatusCode == HttpStatusCode.OK);
        host.Errors.Should().BeEmpty();
    }

    [LinuxFact]
    public async Task An_answer_that_has_arrived_ends_with_an_ordinary_close()
    {
        using var host = new KestrelHost();
        using var reader = await SlowReader.Open(host.Address, Compounds, asksToClose: true);

        await FluentActions.Awaiting(reader.ReadToEnd).Should().NotThrowAsync();
    }

    [Fact]
    public async Task A_refusal_arrives_whole()
    {
        // The connection is closed after it, and what a reset overtakes is lost.
        using var host = new KestrelHost { Capacity = new() { OpenRequests = 1 } };
        using var occupant = await SlowReader.Open(host.Address, Compounds);
        using var refused = await SlowReader.Open(host.Address, Small);

        refused.Status.Should().Be(503);
        await FluentActions.Awaiting(refused.ReadToEnd).Should().NotThrowAsync();
    }

    [LinuxTheory]
    [InlineData("/health")] // sent in chunks: the last one must go out before anybody waits
    [InlineData("/api/v2/elements?q=demir")]
    public async Task An_ordinary_reader_never_notices(string path)
    {
        using var host = new KestrelHost();
        using var client = new HttpClient { BaseAddress = host.Address };
        await client.GetAsync(path);
        var watch = Stopwatch.StartNew();

        for (var i = 0; i < 100; i++) // on one connection, one after the other
            (await client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.OK);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(300), "waiting for each confirmation would take 4 to 50 ms");
    }

    [LinuxFact]
    public async Task Nor_one_who_loads_the_site()
    {
        // These files are compressed while they are sent: in chunks, and nobody confirms the last but one for 40 ms.
        var site = Directory.CreateTempSubdirectory("science-site-").FullName;
        File.WriteAllText(Path.Combine(site, "index.html"), "<!doctype html>");
        File.WriteAllText(Path.Combine(site, "guide.json"), Convert.ToHexString(RandomNumberGenerator.GetBytes(20_000)));
        try
        {
            using var host = new KestrelHost { WebRoot = site };
            using var client = new HttpClient { BaseAddress = host.Address, DefaultRequestHeaders = { { "Accept-Encoding", "gzip" } } };
            await client.GetAsync("/guide.json");
            var watch = Stopwatch.StartNew();

            for (var i = 0; i < 50; i++)
                (await client.GetAsync("/guide.json")).Content.Headers.ContentEncoding.Should().Equal("gzip");

            watch.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(500));
        }
        finally
        {
            Directory.Delete(site, recursive: true);
        }
    }

    [LinuxFact]
    public async Task Once_an_answer_has_arrived_its_connection_closes_in_the_ordinary_way()
    {
        // A reset would make some systems (Windows is one) forget what they have received and not yet handed to the program.
        var closes = new ConcurrentQueue<(int Status, bool IsReset)>();
        using var host = new KestrelHost
        {
            RequestsPerMinute = 1,
            Capacity = new() { OpenRequests = 1 },
            Finished = context => closes.Enqueue((context.Response.StatusCode, context.Features.Get<IConnectionSocketFeature>()!.Socket.LingerState!.Enabled)),
        };

        async Task Ask(string path, string client = "203.0.113.7")
        {
            using var reader = await SlowReader.Open(host.Address, path, client, asksToClose: true);
            await reader.ReadToEnd();
        }

        await Ask(Small);
        await Ask(Small);
        await Ask("/health");
        await Ask("/api/v2/test-crash", "203.0.113.9");
        using (await SlowReader.Open(host.Address, Compounds, "203.0.113.8"))
            await Ask(Small);

        closes.Take(5).Should().Equal((200, false), (429, false), (200, false), (500, false), (503, false));
    }

    [LinuxFact]
    public async Task The_kernel_buffers_of_a_quick_reader_do_not_grow()
    {
        // Linux enlarges them for a connection that is fast, to 4 MB and more, and they stay that large when the reader stops.
        var sizes = new ConcurrentQueue<(int Send, int Receive)>();
        using var host = new KestrelHost
        {
            Finished = context =>
            {
                var socket = context.Features.Get<IConnectionSocketFeature>()!.Socket;
                sizes.Enqueue((socket.SendBufferSize, socket.ReceiveBufferSize));
            },
        };
        using var client = new HttpClient { BaseAddress = host.Address };

        for (var i = 0; i < 10; i++)
            await client.GetByteArrayAsync(Compounds);

        sizes.Max(size => size.Send).Should().BeLessThanOrEqualTo(128 * 1024);
        sizes.Max(size => size.Receive).Should().BeLessThanOrEqualTo(32 * 1024);
    }

    [LinuxFact]
    public async Task A_reader_that_does_not_take_the_rest_is_disconnected()
    {
        using var host = new KestrelHost { Capacity = new() { OpenRequests = 1, TimeToTakeTheRest = TimeSpan.FromSeconds(1) } };
        using var client = new HttpClient { BaseAddress = host.Address };
        using var reader = await SlowReader.Open(host.Address, "/api/v2/elements?pageSize=45");

        await Eventually(async () => (await client.GetAsync(Small)).StatusCode == HttpStatusCode.OK);
        await FluentActions.Awaiting(reader.ReadToEnd).Should().ThrowAsync<SocketException>("the answer is incomplete and must not look finished");
    }

    [Fact]
    public async Task Without_a_gateway_one_address_cannot_take_every_place()
    {
        using var host = new KestrelHost { RequestsPerMinute = 1000 };
        using var client = new HttpClient { BaseAddress = host.Address };
        var readers = new List<SlowReader>();
        try
        {
            for (var i = 0; i < 40; i++)
                readers.Add(await SlowReader.Open(host.Address, Compounds, "203.0.113.7"));
            readers.Should().OnlyContain(reader => reader.Status == 200);

            using var refused = await SlowReader.Open(host.Address, Small, "203.0.113.7");
            refused.Status.Should().Be(429);
            refused.Head.Should().Contain("Retry-After: 1\r\n").And.Contain("application/problem+json").And.Contain("no-store").And.Contain("Connection: close\r\n");

            using var other = await SlowReader.Open(host.Address, Small, "203.0.113.8");
            other.Status.Should().Be(200);
        }
        finally
        {
            readers.ForEach(reader => reader.Dispose());
        }
    }

    [LinuxFact]
    public async Task Nor_with_small_answers_it_never_reads()
    {
        using var host = new KestrelHost { RequestsPerMinute = 1000 };
        var readers = new List<SlowReader>();
        try
        {
            for (var i = 0; i < 40; i++)
                readers.Add(await SlowReader.Open(host.Address, "/api/v2/elements?pageSize=45", "203.0.113.7")); // 30 KB, all in the kernel
            await Task.Delay(TimeSpan.FromSeconds(1));

            using var refused = await SlowReader.Open(host.Address, Small, "203.0.113.7");
            refused.Status.Should().Be(429);
        }
        finally
        {
            readers.ForEach(reader => reader.Dispose());
        }
    }

    [Fact]
    public async Task Nor_with_files_of_the_site()
    {
        var site = Directory.CreateTempSubdirectory("science-site-").FullName;
        File.WriteAllText(Path.Combine(site, "index.html"), "<!doctype html>");
        File.WriteAllBytes(Path.Combine(site, "guide.json"), new byte[4 * MegaByte]);
        var readers = new List<SlowReader>();
        try
        {
            using var host = new KestrelHost { RequestsPerMinute = 1000, WebRoot = site };
            for (var i = 0; i < 100; i++)
                readers.Add(await SlowReader.Open(host.Address, "/guide.json", "203.0.113.7"));
            readers.Should().OnlyContain(reader => reader.Status == 200);

            using var refused = await SlowReader.Open(host.Address, "/guide.json", "203.0.113.7");
            refused.Status.Should().Be(429);
            using var other = await SlowReader.Open(host.Address, "/guide.json", "203.0.113.8");
            other.Status.Should().Be(200);
        }
        finally
        {
            readers.ForEach(reader => reader.Dispose());
            Directory.Delete(site, recursive: true);
        }
    }

    [Fact]
    public async Task What_nobody_reads_stays_with_its_sender()
    {
        // A GET has no use for a body. Kestrel would take a megabyte of it for each connection.
        using var host = new KestrelHost();
        using var sender = await SlowReader.Open(host.Address, Compounds, body: 8 * MegaByte);

        sender.Taken.Should().BeLessThan(MegaByte);
    }

    [Fact]
    public void A_connection_costs_little_and_their_number_has_a_limit()
    {
        using var host = new KestrelHost();
        var limits = host.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits;

        limits.MaxConcurrentConnections.Should().Be(5000);
        limits.MaxRequestHeadersTotalSize.Should().Be(8 * 1024);
    }

    [Fact]
    public void A_reader_must_take_four_kilobytes_a_second()
    {
        // The cut itself is Kestrel's. What matters here: with its default of 240 bytes a list may stay open for two hours.
        using var host = new KestrelHost();
        var limits = host.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits;

        limits.MinResponseDataRate!.BytesPerSecond.Should().Be(4096);
        limits.MinResponseDataRate.GracePeriod.Should().Be(TimeSpan.FromSeconds(10));
    }

    private static async Task ExpectBusy(HttpClient client, string path)
    {
        var watch = Stopwatch.StartNew();
        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, path);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(5));
        response.Headers.CacheControl!.ToString().Should().Be("no-store");
        response.Headers.ConnectionClose.Should().BeTrue("the connections of everybody who was refused would stay for two minutes");
        response.Headers.ETag.Should().BeNull();
        response.Headers.Contains("X-Total-Count").Should().BeFalse();
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["status"]!.GetValue<int>().Should().Be(503);
        problem["title"]!.GetValue<string>().Should().Be("Too many answers at once");
        problem["instance"]!.GetValue<string>().Should().Be(path.Split('?')[0]);
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the memory and the place come back when the readers leave");
            await Task.Delay(50);
        }
    }

    // Only Linux says what a connection still has to send, and the service runs there. Windows needs no less care, but no service.
    private sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute() => Skip = OperatingSystem.IsLinux() ? null : "Needs the socket information of Linux.";
    }

    private sealed class LinuxTheoryAttribute : TheoryAttribute
    {
        public LinuxTheoryAttribute() => Skip = new LinuxFactAttribute().Skip;
    }

    /// <summary>Asks for a path, reads the start of the answer and then nothing more.</summary>
    private sealed class SlowReader : IDisposable
    {
        private readonly Socket _socket = new(SocketType.Stream, ProtocolType.Tcp) { ReceiveBufferSize = 1024, SendBufferSize = 1024 };

        /// <summary>How much of the body the other side has accepted.</summary>
        public int Taken { get; private set; }

        public string Head { get; private set; } = "";

        public int Status => int.Parse(Head.Split(' ')[1]);

        public static async Task<SlowReader> Open(Uri address, string path, string client = "203.0.113.1", int body = 0,
            bool asksToClose = false, string version = "HTTP/1.1")
        {
            var reader = new SlowReader();
            await reader._socket.ConnectAsync(address.Host, address.Port);
            await reader._socket.SendAsync(Encoding.ASCII.GetBytes(
                $"GET {path} {version}\r\nHost: x\r\nX-Forwarded-For: {client}\r\n{(body > 0 ? $"Content-Length: {body}\r\n" : "")}{(asksToClose ? "Connection: close\r\n" : "")}\r\n"));
            await reader.Push(body);
            var start = new byte[1000];
            var length = await reader._socket.ReceiveAsync(start).WaitAsync(TimeSpan.FromSeconds(20));
            reader.Head = Encoding.UTF8.GetString(start, 0, length);
            return reader;
        }

        public void CloseSending() => _socket.Shutdown(SocketShutdown.Send);

        public async Task ReadToEnd()
        {
            var buffer = new byte[4096];
            while (await _socket.ReceiveAsync(buffer).WaitAsync(TimeSpan.FromSeconds(10)) > 0)
            {
            }
        }

        public void Dispose() => _socket.Dispose();

        // Until everything is gone or nothing more goes for a second.
        private async Task Push(int length)
        {
            using var stuck = new CancellationTokenSource();
            var piece = new byte[16 * 1024];
            try
            {
                while (Taken < length)
                {
                    stuck.CancelAfter(TimeSpan.FromSeconds(1));
                    Taken += await _socket.SendAsync(piece, stuck.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // the other side takes no more
            }
        }
    }
}
