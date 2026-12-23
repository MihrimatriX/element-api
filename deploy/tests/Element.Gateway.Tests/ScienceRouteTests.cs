using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StackExchange.Redis;
using Yarp.ReverseProxy.Forwarder;

namespace Element.Gateway.Tests;

/// <summary>
/// The public scientific API as a caller sees it through the gateway. The gateway runs with its real
/// appsettings.json; only the backends are replaced, by one that answers like science-service and says which
/// cluster it was called as.
/// </summary>
public sealed class ScienceRouteTests : IClassFixture<ScienceRouteTests.GatewayFactory>
{
    private const string AnySite = "https://any-site.example";
    private const string ETag = "W/\"5C1E9CE\"";

    private readonly HttpClient _client;

    public ScienceRouteTests(GatewayFactory gateway) => _client = gateway.CreateClient();

    [Theory]
    [InlineData("/api/v2")]
    [InlineData("/api/v2/")]
    [InlineData("/api/v2/elements")]
    [InlineData("/api/v2/elements?q=iyot&block=p&pageSize=5&fields=symbol,names.tr")]
    [InlineData("/api/v2/elements/fe")]
    [InlineData("/api/v2/elements/fe/compounds?page=2")]
    [InlineData("/api/v2/compounds/2244")]
    [InlineData("/api/v2/coverage")]
    [InlineData("/api/v2/openapi.json")]
    [InlineData("/api/v2/tools/molar-mass?formula=CuSO4%C2%B75H2O&mass_g=10")]
    [InlineData("/api/v2/tools/balance?equation=Fe%20%2B%20O2%20-%3E%20Fe2O3")]
    public async Task EveryV2Path_ReachesScienceService_WithGetAndHead_AndIsReadableFromAnySite(string path)
    {
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var response = await SendAsync(method, path);

            response.StatusCode.Should().Be(HttpStatusCode.OK, $"{method} {path}");
            response.Headers.GetValues("X-Test-Cluster").Should().Equal("science-cluster");
            response.Headers.GetValues("X-Test-Target").Should().Equal(path);
            ShouldBeReadableFromAnySite(response);
        }
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task Preflight_IsAnsweredByTheGateway(string method)
    {
        using var response = await SendAsync(HttpMethod.Options, "/api/v2/elements/fe", request =>
        {
            request.Headers.Add("Access-Control-Request-Method", method);
            request.Headers.Add("Access-Control-Request-Headers", "if-none-match");
        });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        response.Headers.GetValues("Access-Control-Allow-Methods").Single().Split(',').Should().Contain(method);
        response.Headers.GetValues("Access-Control-Allow-Headers").Should().Equal("if-none-match");
        response.Headers.Contains("X-Test-Cluster").Should().BeFalse();
    }

    [Fact]
    public async Task CachingHeaders_AndTheRequestId_PassThroughUnchanged()
    {
        using var first = await SendAsync(HttpMethod.Get, "/api/v2/elements/fe", request =>
            request.Headers.Add("X-Request-Id", "trace-1"));
        first.Headers.ETag!.ToString().Should().Be(ETag);
        first.Headers.CacheControl!.ToString().Should().Be("public, max-age=3600");
        // science-service echoes the id as well; the caller must see it once.
        first.Headers.GetValues("X-Request-Id").Should().Equal("trace-1");

        using var second = await SendAsync(HttpMethod.Get, "/api/v2/elements/fe", request =>
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(ETag)));
        second.StatusCode.Should().Be(HttpStatusCode.NotModified);
        second.Headers.ETag!.ToString().Should().Be(ETag);
    }

    [Fact]
    public async Task GzipFromScienceService_IsNotCompressedAgain()
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v2/elements", request =>
            request.Headers.AcceptEncoding.ParseAdd("gzip"));

        response.Content.Headers.ContentEncoding.Should().Equal("gzip");
        await using var body = new GZipStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var record = await JsonDocument.ParseAsync(body);
        record.RootElement.GetProperty("symbol").GetString().Should().Be("Fe");
    }

    [Fact]
    public async Task ErrorsTheGatewayAnswersItself_AreProblems()
    {
        using var down = await SendAsync(HttpMethod.Get, "/api/v2/down");
        down.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        ShouldBeReadableFromAnySite(down);
        await ShouldBeAProblemAsync(down, "/api/v2/down");

        using var client = new HttpRequestMessage(HttpMethod.Post, "/api/v2/elements");
        using var write = await _client.SendAsync(client);
        write.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        await ShouldBeAProblemAsync(write, "/api/v2/elements");
    }

    [Fact]
    public async Task HeadAndGet_ShareThePublicLimit_And429TellsAnySiteWhenToRetry()
    {
        void From(HttpRequestMessage request) => request.Headers.Add("X-Forwarded-For", "203.0.113.90");
        for (var i = 0; i < RateLimitPolicy.PublicPermitLimit; i++)
        {
            using var allowed = await SendAsync(HttpMethod.Head, "/api/v2/elements/fe", From);
            allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var limited = await SendAsync(HttpMethod.Get, "/api/v2/elements/fe", From);

        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter!.Delta!.Value.TotalSeconds.Should().BeInRange(1, 10);
        ShouldBeReadableFromAnySite(limited);
        await ShouldBeAProblemAsync(limited, "/api/v2/elements/fe");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Action<HttpRequestMessage>? change = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Origin", AnySite);
        change?.Invoke(request);
        return await _client.SendAsync(request);
    }

    // Exactly one value: science-service sends CORS headers too, and a browser refuses "*, *".
    private static void ShouldBeReadableFromAnySite(HttpResponseMessage response)
    {
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        response.Headers.GetValues("Access-Control-Expose-Headers").Single().Split(',')
            .Should().BeEquivalentTo("ETag", "Retry-After", "Link", "X-Total-Count", "X-Request-Id");
        response.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
    }

    private static async Task ShouldBeAProblemAsync(HttpResponseMessage response, string instance)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("status").GetInt32().Should().Be((int)response.StatusCode);
        problem.RootElement.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        problem.RootElement.GetProperty("detail").GetString().Should().NotBeNullOrWhiteSpace();
        problem.RootElement.GetProperty("instance").GetString().Should().Be(instance);
    }

    /// <summary>The gateway with its shipped configuration, without Redis and with stand-ins for every backend.</summary>
    public sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
            services.AddSingleton<IForwarderHttpClientFactory, StandInBackends>();
        });
    }

    private sealed class StandInBackends : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(new Backend(context.ClusterId));
    }

    private sealed class Backend(string cluster) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var target = request.RequestUri!.PathAndQuery;
            if (target == "/api/v2/down")
                throw new HttpRequestException("connection refused");

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
            response.Headers.Add("X-Test-Cluster", cluster);
            response.Headers.Add("X-Test-Target", target);
            response.Headers.Add("X-Request-Id", request.Headers.GetValues("X-Request-Id"));
            response.Headers.Add("Access-Control-Allow-Origin", "*");
            response.Headers.Add("Access-Control-Expose-Headers", "ETag,Retry-After");
            response.Headers.TryAddWithoutValidation("ETag", ETag);
            response.Headers.CacheControl = CacheControlHeaderValue.Parse("public, max-age=3600");

            if (request.Headers.IfNoneMatch.Count > 0)
            {
                response.StatusCode = HttpStatusCode.NotModified;
            }
            else if (request.Method == HttpMethod.Get)
            {
                var body = Encoding.UTF8.GetBytes("{\"symbol\":\"Fe\"}");
                var gzip = request.Headers.AcceptEncoding.Any(encoding => encoding.Value == "gzip");
                response.Content = new ByteArrayContent(gzip ? await GzipAsync(body, cancellationToken) : body);
                response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json; charset=utf-8");
                if (gzip)
                    response.Content.Headers.ContentEncoding.Add("gzip");
            }

            return response;
        }

        private static async Task<byte[]> GzipAsync(byte[] body, CancellationToken cancellationToken)
        {
            using var compressed = new MemoryStream();
            await using (var gzip = new GZipStream(compressed, CompressionMode.Compress))
                await gzip.WriteAsync(body, cancellationToken);
            return compressed.ToArray();
        }
    }
}
