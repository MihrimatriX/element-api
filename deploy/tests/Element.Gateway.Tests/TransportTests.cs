using System.Net;
using System.Net.Http.Headers;
using Element.Shared.Http;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Element.Gateway.Tests;

/// <summary>What only a real socket shows: the size a request may have, and what a service is told about its address.</summary>
public sealed class TransportTests(KestrelGateway gateway) : IClassFixture<KestrelGateway>
{
    private const int OneMegabyte = 1_048_576;

    [Theory]
    [InlineData(OneMegabyte, false)]
    [InlineData(OneMegabyte - 1024, true)] // Kestrel counts the framing of the chunks too
    public async Task ABodyOfOneMegabyte_ReachesTheService_Whole(int bytes, bool chunked)
    {
        using var response = await PostAsync(bytes, chunked);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        gateway.ForwardedBytes.Should().Be(bytes);
    }

    [Theory]
    [InlineData(OneMegabyte + 1, false)] // says so in Content-Length
    [InlineData(OneMegabyte + 1, true)]  // is found out while it is being read
    public async Task OneByteMore_Is413_AndNoServiceReadsIt(int bytes, bool chunked)
    {
        using var response = await PostAsync(bytes, chunked);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        gateway.ForwardedBytes.Should().BeNull();
    }

    /// <summary>
    /// catalog and compound put this origin into the links of answers that a cache may keep. It is the configured one, or
    /// else the Host the request was sent to; never a header that a cache does not know it has to tell apart.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("https://api.example")]
    public async Task LinksInAnswers_DoNotPointWhereAClientSays(string? publicApiBase)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(gateway.Address, "/api/v1/categories"));
        request.Headers.Add("X-Forwarded-Host", "evil.example");
        request.Headers.Add("X-Forwarded-Proto", "gopher");
        request.Headers.Add("X-Forwarded-Prefix", "/evil");

        using var client = new HttpClient();
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        OriginInLinks(publicApiBase).Should().Be(publicApiBase ?? gateway.Address.ToString().TrimEnd('/'));
        gateway.Forwarded.Values.Should().NotContain(value => value.Contains("evil") || value.Contains("gopher"));
    }

    private string OriginInLinks(string? publicApiBase)
    {
        var received = new DefaultHttpContext().Request;
        foreach (var (name, value) in gateway.Forwarded)
            received.Headers[name] = value;

        return PublicBaseUrl.Resolve(received, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PUBLIC_API_BASE"] = publicApiBase }).Build());
    }

    private async Task<HttpResponseMessage> PostAsync(int bytes, bool chunked)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(gateway.Address, "/api/v1/auth/login"))
        {
            Content = new ByteArrayContent(new byte[bytes]) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
        };
        request.Headers.TransferEncodingChunked = chunked;
        // Asks before it sends, so that a refusal is an answer and not a connection that breaks under the sender.
        request.Headers.ExpectContinue = true;
        return await client.SendAsync(request);
    }
}
