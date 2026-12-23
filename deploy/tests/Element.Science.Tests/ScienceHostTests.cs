using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Element.Science.Tests;

/// <summary>An endpoint that fails, to see what the host makes of an unexpected exception. MVC finds only top-level controllers.</summary>
[Route("api/v2/test-crash")]
public sealed class CrashController : ControllerBase
{
    /// <summary>Always throws.</summary>
    [HttpGet]
    public IActionResult Get() => throw new InvalidOperationException("secret detail");
}

/// <summary>
/// Hosts science-service in memory with the real JSON snapshots and a throwaway web root (index.html, a hashed asset,
/// a media file) and pins its wire contract: JSON 404s for API misses, SPA fallback, cache policy, security headers,
/// public CORS, the coverage document and the per-IP limit that applies to /api only. Also the same host without a site.
/// </summary>
public sealed class ScienceHostTests : IClassFixture<ScienceHostTests.ScienceFactory>
{
    private readonly ScienceFactory _factory;

    public ScienceHostTests(ScienceFactory factory) => _factory = factory;

    [Fact]
    public async Task Api_miss_is_a_json_404_and_never_the_spa()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v9/unknown");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadAsStringAsync()).Should().NotContain("<html");
    }

    [Fact]
    public async Task Spa_route_falls_back_to_index_html_that_must_revalidate()
    {
        var response = await _factory.CreateClient().GetAsync("/atlas/fe");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("science-test-index");
        response.Headers.CacheControl!.ToString().Should().Be("no-cache");
    }

    [Theory]
    [InlineData("/assets/app-abc123.js", "public, max-age=31536000, immutable")]
    [InlineData("/media/atom.svg", "public, max-age=604800")]
    [InlineData("/index.html", "no-cache")]
    public async Task Static_files_get_the_same_cache_policy_as_nginx(string path, string cacheControl)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.ToString().Should().Be(cacheControl);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/api/v2/coverage")]
    [InlineData("/index.html")]
    public async Task Every_response_carries_the_security_headers(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
    }

    [Fact]
    public async Task Coverage_describes_the_loaded_snapshots()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v2/coverage");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.ToString().Should().Be("public, max-age=3600");
        using var coverage = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = coverage.RootElement;
        root.GetProperty("schemaVersion").GetString().Should().Be("2.0");
        root.GetProperty("elements").GetInt32().Should().Be(118);
        root.GetProperty("compounds").GetInt32().Should().BePositive();
        root.GetProperty("retrievedAt").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("unavailableElementSections").ValueKind.Should().Be(JsonValueKind.Array);
        root.GetProperty("nullMeaning").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Scientific_catalog_is_public_read_only_with_etag()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/elements/fe");
        request.Headers.Add("Origin", "https://any-site.example");

        var response = await _factory.CreateClient().SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag.Should().NotBeNull();
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        response.Headers.GetValues("Access-Control-Expose-Headers").Should().Contain(value => value.Contains("ETag"));
        using var element = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        element.RootElement.GetProperty("symbol").GetString().Should().Be("Fe");
    }

    [Fact]
    public async Task Only_api_requests_are_rate_limited_per_client()
    {
        // Own host: the limiter state must not leak into the other tests.
        await using var factory = new ScienceFactory();
        var client = factory.CreateClient();

        for (var i = 0; i < 300; i++)
        {
            (await client.GetAsync("/api/v2/coverage")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/coverage");
        request.Headers.Add("Origin", "https://any-site.example");
        using var limited = await client.SendAsync(request);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter!.Delta!.Value.TotalSeconds.Should().BeInRange(1, 60);
        limited.Headers.CacheControl!.NoStore.Should().BeTrue();
        limited.Headers.GetValues("Access-Control-Expose-Headers").Should().Contain(value => value.Contains("Retry-After"));
        limited.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var problem = JsonDocument.Parse(await limited.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(429);
        problem.RootElement.GetProperty("title").GetString().Should().Be("Rate Limit Exceeded");
        (await client.GetAsync("/index.html")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Rate_limit_counts_each_client_behind_the_proxy_separately()
    {
        // Own host: the limiter state must not leak into the other tests.
        await using var factory = new ScienceFactory();
        var client = factory.CreateClient();

        async Task<HttpStatusCode> GetAs(string forwardedFor)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/coverage");
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            return (await client.SendAsync(request)).StatusCode;
        }

        for (var i = 0; i < 300; i++)
        {
            (await GetAs("203.0.113.7")).Should().Be(HttpStatusCode.OK);
        }

        // One visitor used up their minute; the next visitor through the same proxy is unaffected.
        (await GetAs("203.0.113.7")).Should().Be(HttpStatusCode.TooManyRequests);
        (await GetAs("203.0.113.8")).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Rate_limit_counts_an_ipv6_network_as_one_client()
    {
        // One subscriber has 2^64 addresses; a new one for every request must not be a way around the limit.
        await using var factory = new ScienceFactory();
        var client = LimitedTo(3, factory).CreateClient();
        Task<HttpStatusCode> GetAs(string address) => Status(client, address);

        for (var i = 1; i <= 3; i++)
            (await GetAs($"2001:db8:0:1:{i}::{i}")).Should().Be(HttpStatusCode.OK);

        (await GetAs("2001:db8:0:1:ffff:ffff:ffff:ffff")).Should().Be(HttpStatusCode.TooManyRequests);
        (await GetAs("2001:db8:0:2::1")).Should().Be(HttpStatusCode.OK, "it is another network");

        // IPv4 clients of a dual-stack socket all share the prefix ::ffff:0:0 and are still separate clients.
        for (var i = 1; i <= 3; i++)
            (await GetAs("::ffff:203.0.113.7")).Should().Be(HttpStatusCode.OK);
        (await GetAs("203.0.113.7")).Should().Be(HttpStatusCode.TooManyRequests, "it is the same client");
        (await GetAs("::ffff:203.0.113.8")).Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("203.0.113.50", HttpStatusCode.TooManyRequests)] // reached this port directly: what it says about itself decides nothing
    [InlineData("10.0.0.5", HttpStatusCode.OK)] // our own proxy
    [InlineData("::ffff:172.18.0.1", HttpStatusCode.OK)] // the same through a dual-stack socket
    [InlineData("127.0.0.1", HttpStatusCode.OK)]
    public async Task Only_a_private_peer_may_name_the_client(string peer, HttpStatusCode afterThree)
    {
        await using var factory = new ScienceFactory();
        var client = LimitedTo(3, factory, IPAddress.Parse(peer)).CreateClient();

        for (var i = 1; i <= 3; i++)
            (await Status(client, $"198.51.100.{i}")).Should().Be(HttpStatusCode.OK);

        (await Status(client, "198.51.100.4")).Should().Be(afterThree);
    }

    // peer is the address at the other end of the connection; the in-memory server has none.
    private static WebApplicationFactory<Program> LimitedTo(int requestsPerMinute, ScienceFactory factory, IPAddress? peer = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Api:RequestsPerMinute", requestsPerMinute.ToString());
            builder.ConfigureServices(services => services.AddTransient<IStartupFilter>(_ => new PeerAddress(peer)));
        });

    private static async Task<HttpStatusCode> Status(HttpClient client, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/coverage");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return (await client.SendAsync(request)).StatusCode;
    }

    private sealed class PeerAddress(IPAddress? address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, continueWith) =>
            {
                context.Connection.RemoteIpAddress = address;
                return continueWith(context);
            });
            next(app);
        };
    }

    [Theory]
    [InlineData("0", 5, HttpStatusCode.OK)]
    [InlineData("3", 3, HttpStatusCode.TooManyRequests)]
    public async Task Rate_limit_is_configurable_and_zero_turns_it_off(string limit, int allowed, HttpStatusCode afterwards)
    {
        await using var factory = new ScienceFactory();
        var client = factory.WithWebHostBuilder(builder => builder.UseSetting("Api:RequestsPerMinute", limit)).CreateClient();

        for (var i = 0; i < allowed; i++)
            (await client.GetAsync("/api/v2/coverage")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/api/v2/coverage")).StatusCode.Should().Be(afterwards);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/info")]
    public async Task Uptime_monitors_can_ask_with_head(string path)
    {
        var response = await _factory.CreateClient().SendAsync(new HttpRequestMessage(HttpMethod.Head, path));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("/api/v2/elements", null)]
    [InlineData("/api/v2/elements", "https://any-site.example")]
    [InlineData("/api/v2/elements?pageSize=0", null)]
    [InlineData("/api/v9/unknown", null)]
    public async Task Every_answer_is_open_to_other_sites_even_when_nobody_asked(string url, string? origin)
    {
        // A shared cache may keep the answer to a request without Origin and hand it to a browser on another site.
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (origin != null)
            request.Headers.Add("Origin", origin);

        var response = await _factory.CreateClient().SendAsync(request);

        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        string.Join(",", response.Headers.GetValues("Access-Control-Expose-Headers")).Split(',', StringSplitOptions.TrimEntries)
            .Should().BeEquivalentTo("ETag", "Retry-After", "Link", "X-Total-Count", "X-Request-Id");
    }

    [Theory]
    [InlineData("POST", "/api/v2")]
    [InlineData("POST", "/api/v2/elements")]
    [InlineData("PUT", "/api/v2/elements/fe")]
    [InlineData("DELETE", "/api/v2/elements/fe/compounds")]
    [InlineData("PATCH", "/api/v2/tools/molar-mass")]
    [InlineData("OPTIONS", "/api/v2/coverage")]
    public async Task Writing_to_a_known_route_is_a_405_that_names_the_methods(string method, string path)
    {
        var response = await _factory.CreateClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        response.Content.Headers.Allow.Should().BeEquivalentTo("GET", "HEAD");
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.ToString().Should().Be("no-store");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(405);
        problem.RootElement.GetProperty("detail").GetString().Should().Contain("GET");
        problem.RootElement.GetProperty("instance").GetString().Should().Be(path);
    }

    [Theory]
    [InlineData("POST", "/api/v2/nothing")]
    [InlineData("POST", "/api/v2/elements/fe/nothing")]
    [InlineData("DELETE", "/api/v9/unknown")]
    public async Task Writing_to_an_unknown_route_is_a_404(string method, string path)
    {
        var response = await _factory.CreateClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("X-Request-Id", "trace-42", "trace-42")]
    [InlineData("X-Request-Id", "  trace 42 ", "trace 42")]
    [InlineData("X-Correlation-Id", "legacy-7", "legacy-7")]
    public async Task Request_id_of_the_caller_comes_back(string header, string sent, string returned)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/coverage");
        request.Headers.TryAddWithoutValidation(header, sent);

        var response = await _factory.CreateClient().SendAsync(request);

        response.Headers.GetValues("X-Request-Id").Should().Equal(returned);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("ağ-geçidi")] // not a legal response header value: echoing it would fail the request
    public async Task Request_without_a_usable_id_gets_a_new_one(string? sent)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v9/unknown");
        if (sent != null)
            request.Headers.TryAddWithoutValidation("X-Request-Id", sent);

        var response = await _factory.CreateClient().SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.GetValues("X-Request-Id").Single().Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public async Task Long_request_ids_are_cut_so_a_client_cannot_flood_the_logs()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("X-Request-Id", new string('x', 500));

        var response = await _factory.CreateClient().SendAsync(request);

        response.Headers.GetValues("X-Request-Id").Single().Should().Be(new string('x', 128));
    }

    [Fact]
    public async Task Crash_is_a_problem_with_the_usual_headers_and_a_request_id_that_is_in_the_log()
    {
        var log = new ScopeLog();
        await using var factory = new ScienceFactory();
        var client = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddControllers().AddApplicationPart(typeof(CrashController).Assembly);
            services.AddSingleton<ILoggerProvider>(log);
        })).CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/test-crash");
        request.Headers.Add("X-Request-Id", "find-me");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        response.Headers.CacheControl!.ToString().Should().Be("no-store");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("X-Request-Id").Should().Equal("find-me");
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("\"instance\":\"/api/v2/test-crash\"").And.NotContain("secret detail");
        log.ScopesOfErrors.Should().Contain(scope => scope.Contains("find-me"));
        // ASP.NET opens a scope of its own with a RequestId; ours must not give the same name a second meaning.
        log.PropertiesOfErrors.Where(property => property.Key == "RequestId").Should().ContainSingle();
        log.PropertiesOfErrors.Should().Contain(property => property.Key == "XRequestId" && property.Value!.Equals("find-me"));
    }

    [Fact]
    public async Task Without_a_site_the_root_leads_to_the_api_and_everything_else_is_a_json_404()
    {
        await using var factory = new ScienceFactory();
        var emptyWebRoot = Directory.CreateTempSubdirectory("element-science-no-site-").FullName;
        try
        {
            var client = factory.WithWebHostBuilder(builder => builder.UseWebRoot(emptyWebRoot))
                .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

            var root = await client.GetAsync("/");
            root.StatusCode.Should().Be(HttpStatusCode.Redirect);
            root.Headers.Location!.ToString().Should().Be("/api/v2");
            (await client.GetAsync("/api/v2")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);

            foreach (var path in new[] { "/atlas/fe", "/favicon.ico" })
            {
                var miss = await client.GetAsync(path);
                miss.StatusCode.Should().Be(HttpStatusCode.NotFound);
                miss.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
                miss.Headers.CacheControl!.NoStore.Should().BeTrue();
            }

            foreach (var path in new[] { "/", "/health", "/health/live", "/health/ready", "/info", "/api/v2/elements" })
            {
                var write = await client.PostAsync(path, null);
                write.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed, path);
                write.Content.Headers.Allow.Should().BeEquivalentTo("GET", "HEAD");
                write.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
                write.Headers.CacheControl!.NoStore.Should().BeTrue();
            }

            (await client.PostAsync("/nothing", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            Directory.Delete(emptyWebRoot, recursive: true);
        }
    }

    // Remembers the scopes that were open whenever an error was logged.
    private sealed class ScopeLog : ILoggerProvider, ILogger, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public List<string> ScopesOfErrors { get; } = [];

        public List<KeyValuePair<string, object?>> PropertiesOfErrors { get; } = [];

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => _scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            _scopes.ForEachScope((scope, scopes) => scopes.Add(scope?.ToString() ?? ""), ScopesOfErrors);
            _scopes.ForEachScope((scope, all) => all.AddRange(scope as IEnumerable<KeyValuePair<string, object?>> ?? []), PropertiesOfErrors);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Science host with a small generated web root, so static-file rules can be checked without a web-app build.</summary>
    public sealed class ScienceFactory : WebApplicationFactory<Program>
    {
        private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "element-science-tests-" + Guid.NewGuid().ToString("N"));

        public ScienceFactory()
        {
            Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
            Directory.CreateDirectory(Path.Combine(_webRoot, "media"));
            File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!doctype html><title>science-test-index</title>");
            File.WriteAllText(Path.Combine(_webRoot, "assets", "app-abc123.js"), "console.log('x');");
            File.WriteAllText(Path.Combine(_webRoot, "media", "atom.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseWebRoot(_webRoot);

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try
            {
                Directory.Delete(_webRoot, recursive: true);
            }
            catch (IOException)
            {
                // Best effort; the OS temp folder is cleaned eventually.
            }
        }
    }
}
