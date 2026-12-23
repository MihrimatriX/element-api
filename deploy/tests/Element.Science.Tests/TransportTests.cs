using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace Element.Science.Tests;

/// <summary>What goes over the wire around an answer: HEAD, compression, caches and the spelling of JSON. On a real socket.</summary>
public sealed partial class TransportTests(KestrelHost host) : IClassFixture<KestrelHost>
{
    private readonly HttpClient _client = new() { BaseAddress = host.Address };

    [Theory]
    [InlineData("/api/v2/elements/fe")]
    [InlineData("/api/v2/elements?view=full&pageSize=250")]
    [InlineData("/api/v2/elements?format=csv")]
    [InlineData("/api/v2/elements/random")]
    [InlineData("/api/v2/tools/molar-mass?formula=H2O")]
    [InlineData("/api/v2/elements/zz")]
    [InlineData("/health")]
    public async Task Head_sends_the_headers_of_get_and_no_body(string path)
    {
        // Two requests on one connection: a body after the first answer would be read as the start of the second.
        var text = await Exchange($"HEAD {path} HTTP/1.1\r\nHost: x\r\n\r\nGET /health/live HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n");

        var answers = text.Split("HTTP/1.1 ", StringSplitOptions.RemoveEmptyEntries);
        answers.Should().HaveCount(2, text);
        answers[0].Should().EndWith("\r\n\r\n").And.Contain("Content-Type:");
        answers[1].Should().StartWith("200 OK").And.Contain("{\"status\":\"Healthy\"}");
    }

    [Theory]
    [InlineData("/api/v2/elements/fe")]
    [InlineData("/api/v2/nothing")]
    [InlineData("/health")]
    public async Task No_answer_names_the_server_software(string path)
    {
        using var response = await _client.GetAsync(path);

        response.Headers.Contains("Server").Should().BeFalse();
    }

    [Theory]
    [InlineData("istek-ı")]
    [InlineData("é")]
    public async Task A_request_id_that_no_header_can_carry_is_replaced(string id)
    {
        // The server reads headers as UTF-8 but writes them as ASCII, so sending this one back would be a 500.
        var text = await Exchange($"GET /health HTTP/1.1\r\nHost: x\r\nX-Request-Id: {id}\r\nConnection: close\r\n\r\n");

        text.Should().StartWith("HTTP/1.1 200 OK").And.MatchRegex("X-Request-Id: [0-9a-f]{32}\r\n");
    }

    [Theory]
    [InlineData("/api/v2/elements?view=full&pageSize=250")]
    [InlineData("/api/v2/compounds?view=full&pageSize=250")]
    [InlineData("/api/v2/elements?pageSize=250")]
    [InlineData("/api/v2/elements/fe")]
    [InlineData("/api/v2/elements?view=full&pageSize=250&format=csv")]
    public async Task Brotli_which_browsers_prefer_is_never_larger_than_gzip(string path)
    {
        var plain = (await Encoded(path, "identity")).Length;
        var gzip = (await Encoded(path, "gzip")).Length;
        var brotli = (await Encoded(path, "br")).Length;

        gzip.Should().BeLessThan(plain);
        brotli.Should().BeLessThanOrEqualTo(gzip);
    }

    private async Task<byte[]> Encoded(string path, string encoding)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Accept-Encoding", encoding);
        using var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.Should().Equal(encoding == "identity" ? [] : [encoding]);
        return await response.Content.ReadAsByteArrayAsync();
    }

    [Theory]
    [InlineData("/api/v2/elements/fe")] // made for each request
    [InlineData("/api/v2/compounds?view=full&pageSize=250&page=1")] // kept in memory and shared
    [InlineData("/api/v2/elements?view=full&pageSize=250&page=1&format=csv")]
    public async Task Every_encoding_unpacks_to_the_same_body(string path)
    {
        // Brotli first, at an address no other test uses: what is in memory then must not reach a caller who cannot read it.
        var bodies = new List<string>();
        foreach (var encoding in new[] { "br", "identity", "gzip", "br" })
        {
            var packed = new MemoryStream(await Encoded(path, encoding));
            using Stream body = encoding switch
            {
                "br" => new BrotliStream(packed, CompressionMode.Decompress),
                "gzip" => new GZipStream(packed, CompressionMode.Decompress),
                _ => packed,
            };
            bodies.Add(await new StreamReader(body).ReadToEndAsync());
        }

        bodies.Distinct().Should().ContainSingle().Which.Should().Contain("symbol", "it is readable");
    }

    [Theory]
    [InlineData("/api/v2/elements/fe", "gzip")]
    [InlineData("/api/v2/elements/fe", "br")]
    [InlineData("/api/v2/elements/fe", null)]
    [InlineData("/api/v2/elements?format=csv", "gzip")]
    [InlineData("/api/v2/tools/molar-mass?formula=H2O", "gzip")]
    public async Task Vary_is_the_same_on_200_304_and_head(string path, string? encoding)
    {
        async Task<HttpResponseMessage> Send(HttpMethod method, string? tag = null)
        {
            var request = new HttpRequestMessage(method, path);
            if (encoding != null)
                request.Headers.Add("Accept-Encoding", encoding);
            if (tag != null)
                request.Headers.Add("If-None-Match", tag);
            return await _client.SendAsync(request);
        }

        using var full = await Send(HttpMethod.Get);
        using var head = await Send(HttpMethod.Head);
        using var unchanged = await Send(HttpMethod.Get, full.Headers.ETag!.ToString());

        unchanged.StatusCode.Should().Be(HttpStatusCode.NotModified);
        foreach (var response in new[] { full, head, unchanged })
            response.Headers.Vary.Should().Equal("Accept-Encoding");
    }

    [Theory]
    [InlineData("/api/v2/elements?pageSize=250", "Kurşun", "Gümüş", "Alüminyum")]
    [InlineData("/api/v2/elements/cu", "Bakır")]
    [InlineData("/api/v2/elements/random?ids=cu", "Bakır")]
    [InlineData("/api/v2/elements/cu/neighbors", "Gümüş")]
    [InlineData("/api/v2/elements/compare?ids=cu,ag&properties=density", "Bakır", "g/cm³")]
    [InlineData("/api/v2/compounds/co2", "Karbon")]
    [InlineData("/api/v2/search?q=bak%C4%B1r%20%26%20%3E%2B", "\"bakır & >+\"")]
    [InlineData("/api/v2/elements?pageSize=1&q=%C4%B1%26a=b", "\"count\":")]
    [InlineData("/api/v2/classifications", "Geçiş metali", "state=solid")]
    [InlineData("/api/v2/properties/density", "Yoğunluk")]
    [InlineData("/api/v2/coverage", "nullMeaning")]
    [InlineData("/api/v2", "Fe %2B O2 -> Fe2O3")]
    [InlineData("/api/v2/tools/balance?equation=Fe%2BO2-%3EFe2O3", "4 Fe + 3 O2 -> 2 Fe2O3")]
    [InlineData("/api/v2/elements/%C4%B1%26%3E", "'ı&>'")] // a problem written by MVC
    [InlineData("/api/v2/yok%C4%B1%26%3E", "/api/v2/yokı&>")] // a problem written by the fallback
    public async Task Json_is_readable_as_it_is_sent(string path, params string[] expected)
    {
        using var response = await _client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        body.Should().ContainAll(expected);
        UnicodeEscape().Match(body).Value.Should().BeEmpty();
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
    }

    private async Task<string> Exchange(string request)
    {
        using var socket = new TcpClient();
        await socket.ConnectAsync(host.Address.Host, host.Address.Port);
        await using var stream = socket.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request));
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));
    }

    [GeneratedRegex(@"\\u[0-9A-Fa-f]{4}")]
    private static partial Regex UnicodeEscape();
}
