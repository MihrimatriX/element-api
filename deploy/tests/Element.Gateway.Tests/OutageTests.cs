using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Element.Gateway.Callers;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StackExchange.Redis;

namespace Element.Gateway.Tests;

/// <summary>What a caller sees, and how soon, when something behind the gateway is away. Real sockets, no fakes in between.</summary>
public class OutageTests
{
    private const string ScienceAddress = "ReverseProxy:Clusters:science-cluster:Destinations:destination1:Address";

    [Fact]
    public async Task AServiceThatDoesNotAcceptTheConnection_Is502_InAFewSeconds()
    {
        // TEST-NET-1 is routed nowhere, so the connection gets no answer at all.
        await using var gateway = Gateway((ScienceAddress, "http://192.0.2.1:8080"));

        var (response, took) = await GetAsync(gateway, "/api/v2/elements");

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        took.Should().BeLessThan(TimeSpan.FromSeconds(5));
        await ShouldBeAProblemOfTheV2ContractAsync(response, "https://tools.ietf.org/html/rfc9110#section-15.6.3");
    }

    [Fact]
    public async Task AConnectionThatTookTooLong_IsNamedATimeout_NotACancellation()
    {
        using var client = new HttpClient(new SocketsHttpHandler { ConnectCallback = UpstreamConnection.OpenAsync, UseProxy = false });

        var failure = await client.Invoking(caller => caller.GetAsync("http://192.0.2.1:8080"))
            .Should().ThrowAsync<HttpRequestException>();

        failure.WithInnerException<SocketException>().Which.SocketErrorCode.Should().Be(SocketError.TimedOut);
    }

    [Fact]
    public async Task AServiceThatTakesTheRequestAndStaysSilent_Is504_AfterItsLimit()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start(); // the operating system accepts; nobody ever reads
        await using var gateway = Gateway(
            (ScienceAddress, AddressOf(silent)),
            ("ReverseProxy:Clusters:science-cluster:HttpRequest:ActivityTimeout", "00:00:01"));

        var (response, took) = await GetAsync(gateway, "/api/v2/elements");

        response.StatusCode.Should().Be(HttpStatusCode.GatewayTimeout);
        took.Should().BeLessThan(TimeSpan.FromSeconds(5));
        await ShouldBeAProblemOfTheV2ContractAsync(response, "https://tools.ietf.org/html/rfc9110#section-15.6.5");
    }

    [Theory]
    [InlineData(48, HttpStatusCode.OK)]
    [InlineData(100, HttpStatusCode.BadGateway)] // over the 64 KB SocketsHttpHandler reads
    public async Task AServiceThatSendsHugeHeaders_IsPassedOn_OrIsACleanProblem(int kilobytes, HttpStatusCode expected)
    {
        var link = string.Concat(Enumerable.Repeat($"Link: <{new string('q', 1000)}>; rel=\"next\"\r\n", kilobytes));
        using var verbose = Answering($"HTTP/1.1 200 OK\r\n{link}Content-Length: 2\r\n\r\n{{}}");
        await using var gateway = Gateway((ScienceAddress, AddressOf(verbose)));

        var (response, _) = await GetAsync(gateway, "/api/v2/elements", ("Origin", "https://any-site.example"));

        response.StatusCode.Should().Be(expected);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        if (expected == HttpStatusCode.OK)
        {
            response.Headers.GetValues("Link").Should().HaveCount(kilobytes);
        }
        else
        {
            response.Headers.Contains("Link").Should().BeFalse();
            await ShouldBeAProblemOfTheV2ContractAsync(response, "https://tools.ietf.org/html/rfc9110#section-15.6.3");
        }
    }

    /// <summary>science-service limits what it carries in total and says so itself; the gateway must not talk over it.</summary>
    [Fact]
    public async Task AServiceThatIsFull_SaysSoItself()
    {
        const string body = """{"type":"about:blank","title":"Busy","status":503,"detail":"Try again."}""";
        using var full = Answering(
            $"HTTP/1.1 503 Service Unavailable\r\nRetry-After: 2\r\nCache-Control: no-store\r\nContent-Type: application/problem+json\r\nContent-Length: {body.Length}\r\n\r\n{body}");
        await using var gateway = Gateway((ScienceAddress, AddressOf(full)));

        var (response, _) = await GetAsync(gateway, "/api/v2/elements");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(2));
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadAsStringAsync()).Should().Be(body);
    }

    /// <summary>science-service hangs up on a reader that is too slow. A caller must not take the half for the whole.</summary>
    [Theory]
    [InlineData("Content-Length: 100000\r\n\r\n{\"results\":[")]
    [InlineData("Transfer-Encoding: chunked\r\n\r\nc\r\n{\"results\":[\r\n")]
    public async Task AnAnswerThatBreaksOff_BreaksOffForTheCallerToo(string half)
    {
        using var service = Answering($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n{half}", thenHangUp: true);
        using var gateway = new KestrelGateway { ScienceAddress = AddressOf(service) };
        using var client = new HttpClient();

        var read = () => client.GetStringAsync(new Uri(gateway.Address, "/api/v2/elements"));

        await read.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task RedisAway_RefusesProtectedRequestsAtOnce_AndPublicOnesDoNotNotice()
    {
        await using var gateway = Gateway(services =>
            services.AddSingleton<IApiKeyDirectory>(new FakeKeyDirectory(new ApiKeyOwner(Guid.NewGuid(), 10))),
            ("RedisConnection", "127.0.0.1:1"),
            (ScienceAddress, "http://127.0.0.1:1"));

        var (refused, took) = await GetAsync(gateway, "/api/v1/orders", ("X-API-Key", ApiKeyTests.Valid));
        refused.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        await ShouldSayComeBackAsync(refused, "Service Unavailable");
        took.Should().BeLessThan(TimeSpan.FromSeconds(3));

        // Forwarded, to a service that is away as well.
        (await GetAsync(gateway, "/api/v2/elements")).Response.StatusCode.Should().Be(HttpStatusCode.BadGateway);

        using var health = await gateway.CreateClient().GetAsync("/health");
        health.StatusCode.Should().Be(HttpStatusCode.OK);
        (await health.Content.ReadAsStringAsync()).Should().Contain("Degraded");
    }

    [Fact]
    public async Task IdentityAway_Is503_NotABadKey()
    {
        await using var gateway = Gateway(services =>
        {
            var store = new FakeCallerStore();
            services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
            services.AddSingleton<IRememberedKeys>(store);
            services.AddSingleton<IRequestCounter>(store);
        }, ("IdentityServiceInternalUrl", "http://192.0.2.1:8080"));

        var (response, took) = await GetAsync(gateway, "/api/v1/orders", ("X-API-Key", ApiKeyTests.Valid));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        took.Should().BeLessThan(TimeSpan.FromSeconds(4));
        await ShouldSayComeBackAsync(response, "Service Unavailable");
    }

    /// <summary>The services of v1 say it themselves when their database is away. When the service is away the gateway has to.</summary>
    [Theory]
    [InlineData("/api/v1/market/board", "element-cluster")]
    [InlineData("/api/v1/compounds", "compound-cluster")]
    [InlineData("/api/v1/auth/capabilities", "identity-cluster")]
    [InlineData("/api/v1/stock", "inventory-cluster")]
    public async Task AServiceOfV1ThatIsAway_IsAProblemThatSaysWhenToComeBack(string path, string cluster)
    {
        await using var gateway = Gateway(($"ReverseProxy:Clusters:{cluster}:Destinations:destination1:Address", "http://127.0.0.1:1"));

        var (response, _) = await GetAsync(gateway, path, ("Origin", "http://localhost:5173"));

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("http://localhost:5173");
        await ShouldSayComeBackAsync(response, "Bad Gateway");
    }

    [Fact]
    public async Task AMethodThatAV1AddressDoesNotHave_IsAProblem_WithoutAReasonToComeBack()
    {
        await using var gateway = Gateway();

        using var response = await gateway.CreateClient().PostAsync("/api/v1/compounds", null);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.Contains("Retry-After").Should().BeFalse();
    }

    /// <summary>
    /// ASP.NET Core answers an unknown address, a wrong method and a missing session without a body. A caller must
    /// not have to guess, so the gateway says it; the headers of the service stay.
    /// </summary>
    [Theory]
    [InlineData("404 Not Found", "", "There is nothing at this address.")]
    [InlineData("405 Method Not Allowed", "Allow: DELETE\r\n", "GET is not possible here. The Allow header lists what is.")]
    [InlineData("401 Unauthorized", "WWW-Authenticate: Bearer\r\n", "Sign in first. This address works with a session, not with an API key.")]
    public async Task AnErrorAServiceDoesNotExplain_IsExplainedByTheGateway(string status, string header, string detail)
    {
        using var terse = Answering($"HTTP/1.1 {status}\r\n{header}Content-Length: 0\r\n\r\n");
        await using var gateway = Gateway(("ReverseProxy:Clusters:identity-cluster:Destinations:destination1:Address", AddressOf(terse)));

        var (response, _) = await GetAsync(gateway, "/api/v1/api-keys/nothing");

        ((int)response.StatusCode).ToString().Should().Be(status[..3]);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.Contains("Retry-After").Should().BeFalse();
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("detail").GetString().Should().Be(detail);
        if (status.StartsWith("405"))
            response.Content.Headers.Allow.Should().Equal("DELETE");
        if (status.StartsWith("401"))
            response.Headers.WwwAuthenticate.ToString().Should().Be("Bearer");
    }

    /// <summary>An answer without a body is only a riddle when it is an error.</summary>
    [Fact]
    public async Task ASuccessWithoutABody_StaysAsItIs()
    {
        using var done = Answering("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n");
        await using var gateway = Gateway(("ReverseProxy:Clusters:identity-cluster:Destinations:destination1:Address", AddressOf(done)));

        var (response, _) = await GetAsync(gateway, "/api/v1/api-keys");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentLength.Should().Be(0);
    }

    /// <summary>A service that gives every caller these bytes and then keeps the connection, or drops it.</summary>
    private static TcpListener Answering(string answer, bool thenHangUp = false)
    {
        var service = new TcpListener(IPAddress.Loopback, 0);
        service.Start();
        _ = Task.Run(async () =>
        {
            using var connection = await service.AcceptTcpClientAsync();
            var stream = connection.GetStream();
            _ = await stream.ReadAsync(new byte[8192]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
            if (!thenHangUp)
                _ = await stream.ReadAsync(new byte[1]); // until the gateway hangs up
        });
        return service;
    }

    private static string AddressOf(TcpListener service) => $"http://127.0.0.1:{((IPEndPoint)service.LocalEndpoint).Port}";

    private static async Task ShouldBeAProblemOfTheV2ContractAsync(HttpResponseMessage response, string type)
    {
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(5));
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("type").GetString().Should().Be(type);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be((int)response.StatusCode);
    }

    private static async Task ShouldSayComeBackAsync(HttpResponseMessage response, string title)
    {
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(5));
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("title").GetString().Should().Be(title);
        problem.RootElement.GetProperty("detail").GetString().Should().EndWith("Try again in a few seconds.");
    }

    private static WebApplicationFactory<Program> Gateway(params (string Key, string Value)[] settings) =>
        Gateway(services => services.AddSingleton(Mock.Of<IConnectionMultiplexer>()), settings);

    private static WebApplicationFactory<Program> Gateway(
        Action<IServiceCollection> configure, params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings)
                builder.UseSetting(key, value);
            builder.ConfigureTestServices(configure);
        });

    private static async Task<(HttpResponseMessage Response, TimeSpan Took)> GetAsync(
        WebApplicationFactory<Program> gateway, string path, params (string Name, string Value)[] headers)
    {
        var client = gateway.CreateClient(); // starts the host; not part of the measurement
        foreach (var (name, value) in headers)
            client.DefaultRequestHeaders.Add(name, value);

        var clock = Stopwatch.StartNew();
        var response = await client.GetAsync(path);
        return (response, clock.Elapsed);
    }
}
