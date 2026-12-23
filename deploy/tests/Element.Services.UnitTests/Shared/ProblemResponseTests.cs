using System.Text;
using Element.Shared.Http;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace Element.Services.UnitTests.Shared;

/// <summary>Every error a .NET service writes outside a controller has this one shape; clients parse it.</summary>
public class ProblemResponseTests
{
    [Fact]
    public async Task WritesTheWholeBody_InTheOrderAndSpellingClientsKnow()
    {
        var context = Context();

        await ProblemResponse.WriteAsync(context, 429, "Rate Limit Exceeded", "Too many requests.");

        context.Response.StatusCode.Should().Be(429);
        context.Response.ContentType.Should().Be("application/problem+json");
        Body(context).Should().Be(
            "{\"type\":\"https://httpstatuses.com/429\",\"title\":\"Rate Limit Exceeded\",\"status\":429,"
            + "\"detail\":\"Too many requests.\",\"instance\":\"/api/v1/orders\"}");
    }

    [Theory]
    [InlineData("", "no-store")]
    [InlineData("public, max-age=3600", "no-store")]
    [InlineData("private, no-store", "private, no-store")]
    public async Task NoCacheKeepsAnError_AndAStricterRuleStays(string already, string expected)
    {
        var context = Context();
        if (already.Length > 0) context.Response.Headers.CacheControl = already;

        await ProblemResponse.WriteAsync(context, 401, "Authentication Failed", "No key.");

        context.Response.Headers.CacheControl.ToString().Should().Be(expected);
    }

    private static DefaultHttpContext Context()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/orders";
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());
}
