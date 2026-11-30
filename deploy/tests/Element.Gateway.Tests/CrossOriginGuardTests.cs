using System.Text.Json;
using Element.Gateway.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace Element.Gateway.Tests;

/// <summary>
/// The web session travels in cookies, which a browser attaches to requests another site makes it send. These
/// tests pin which requests the gateway lets through (ADR 0009): everything that only reads, everything of
/// the web app, and scripts that carry no session cookie.
/// </summary>
public class CrossOriginGuardTests
{
    private const string WebApp = "https://elements.example";
    private static readonly TrustedOrigins Origins = new([WebApp, "http://localhost:5173/"]);

    [Theory]
    [InlineData("same-origin", "", RequestSource.Trusted)]
    [InlineData("same-origin", "null", RequestSource.Trusted)]
    [InlineData("none", "", RequestSource.Trusted)]
    [InlineData("same-site", WebApp, RequestSource.Trusted)]
    [InlineData("same-site", "http://localhost:5173", RequestSource.Trusted)]
    [InlineData("cross-site", WebApp, RequestSource.Trusted)]
    [InlineData("", WebApp, RequestSource.Trusted)]
    [InlineData("", "HTTPS://ELEMENTS.EXAMPLE", RequestSource.Trusted)]
    [InlineData("same-site", "https://blog.elements.example", RequestSource.CrossOrigin)]
    [InlineData("same-site", "", RequestSource.CrossOrigin)]
    [InlineData("cross-site", "https://evil.example", RequestSource.CrossOrigin)]
    [InlineData("cross-site", "", RequestSource.CrossOrigin)]
    [InlineData("", "https://evil.example", RequestSource.CrossOrigin)]
    [InlineData("", "null", RequestSource.CrossOrigin)]
    [InlineData("", "https://elements.example.evil.example", RequestSource.CrossOrigin)]
    [InlineData("something-new", WebApp, RequestSource.Trusted)]
    [InlineData("something-new", "", RequestSource.CrossOrigin)]
    [InlineData("", "", RequestSource.NotABrowser)]
    public void Classify_ReadsWhatTheBrowserSaysAboutThePage(string fetchSite, string origin, RequestSource expected)
    {
        var request = new DefaultHttpContext().Request;
        if (fetchSite.Length > 0) request.Headers["Sec-Fetch-Site"] = fetchSite;
        if (origin.Length > 0) request.Headers.Origin = origin;

        Origins.Classify(request).Should().Be(expected);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    public async Task RequestsThatOnlyRead_AlwaysPass_EvenFromAnotherSiteWithTheCookie(string method)
    {
        var (status, passed) = await SendAsync(method, origin: "https://evil.example", fetchSite: "cross-site", withSessionCookie: true);

        passed.Should().BeTrue();
        status.Should().Be(StatusCodes.Status200OK);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task AChange_FromAnotherSite_IsRefused_WithOrWithoutTheCookie(string method)
    {
        var withCookie = await SendAsync(method, origin: "https://evil.example", fetchSite: "cross-site", withSessionCookie: true);
        // Signing someone in to an account of the attacker's choosing carries no cookie yet.
        var withoutCookie = await SendAsync(method, origin: "https://evil.example", fetchSite: "cross-site", withSessionCookie: false);

        withCookie.Should().Be((StatusCodes.Status403Forbidden, false));
        withoutCookie.Should().Be((StatusCodes.Status403Forbidden, false));
    }

    [Fact]
    public async Task AChange_FromTheWebApp_Passes()
    {
        (await SendAsync("POST", origin: WebApp, fetchSite: "same-origin", withSessionCookie: true)).Passed.Should().BeTrue();
        (await SendAsync("POST", origin: "http://localhost:5173", fetchSite: "same-site", withSessionCookie: true)).Passed.Should().BeTrue();
        (await SendAsync("DELETE", origin: WebApp, fetchSite: null, withSessionCookie: true)).Passed.Should().BeTrue();
    }

    [Fact]
    public async Task AChange_FromAScript_Passes_UnlessItCarriesTheSessionCookie()
    {
        // curl with an API key or a Bearer token: no browser, no cookie, nothing to forge.
        (await SendAsync("POST", origin: null, fetchSite: null, withSessionCookie: false)).Passed.Should().BeTrue();

        var withCookie = await SendAsync("POST", origin: null, fetchSite: null, withSessionCookie: true);
        withCookie.Should().Be((StatusCodes.Status403Forbidden, false));
    }

    [Theory]
    [InlineData("element_session")]
    [InlineData("element_refresh")]
    public async Task EitherSessionCookie_CountsAsCarryingTheSession(string cookieName)
    {
        var context = Request("POST");
        context.Request.Headers.Cookie = $"{cookieName}=anything";
        var passed = false;

        await new CrossOriginGuardMiddleware(_ => { passed = true; return Task.CompletedTask; }, Origins).InvokeAsync(context);

        passed.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task ARefusal_IsAProblemDocument_ThatSaysWhatToDo()
    {
        var context = Request("POST");
        context.Request.Headers.Cookie = "element_session=anything";
        context.Response.Body = new MemoryStream();

        await new CrossOriginGuardMiddleware(_ => Task.CompletedTask, Origins).InvokeAsync(context);

        context.Response.ContentType.Should().Be("application/problem+json");
        context.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        context.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(context.Response.Body);
        problem.RootElement.GetProperty("title").GetString().Should().Be("Cross-Origin Request Refused");
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(403);
        problem.RootElement.GetProperty("detail").GetString().Should().Contain("X-API-Key");
        problem.RootElement.GetProperty("instance").GetString().Should().Be("/api/v1/orders");
    }

    private static DefaultHttpContext Request(string method)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = "/api/v1/orders";
        return context;
    }

    private static async Task<(int Status, bool Passed)> SendAsync(string method, string? origin, string? fetchSite, bool withSessionCookie)
    {
        var context = Request(method);
        if (origin is not null) context.Request.Headers.Origin = origin;
        if (fetchSite is not null) context.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        if (withSessionCookie) context.Request.Headers.Cookie = "element_session=anything; element_refresh=anything";
        var passed = false;

        await new CrossOriginGuardMiddleware(_ => { passed = true; return Task.CompletedTask; }, Origins).InvokeAsync(context);

        return (context.Response.StatusCode, passed);
    }
}
