using Element.Shared.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Element.Services.UnitTests.Shared;

public class PublicBaseUrlTests
{
    [Fact]
    public void Links_point_at_the_configured_origin_whatever_the_request_says()
    {
        var request = Request(forwardedProto: "http", forwardedHost: "evil.example");

        Assert.Equal("https://api.example", PublicBaseUrl.Resolve(request, Settings(" https://api.example/ ")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Without_a_configured_origin_the_forwarded_one_is_used(string? configured) =>
        Assert.Equal("https://atlas.example", PublicBaseUrl.Resolve(Request("https", "atlas.example"), Settings(configured)));

    [Fact]
    public void Without_a_proxy_it_is_the_address_of_the_request() =>
        Assert.Equal("http://localhost:5002", PublicBaseUrl.Resolve(Request(null, null), Settings(null)));

    private static HttpRequest Request(string? forwardedProto, string? forwardedHost)
    {
        var request = new DefaultHttpContext().Request;
        request.Scheme = "http";
        request.Host = new HostString("localhost", 5002);
        if (forwardedProto != null) request.Headers["X-Forwarded-Proto"] = forwardedProto;
        if (forwardedHost != null) request.Headers["X-Forwarded-Host"] = forwardedHost;
        return request;
    }

    private static IConfiguration Settings(string? publicApiBase) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["PUBLIC_API_BASE"] = publicApiBase }).Build();
}
