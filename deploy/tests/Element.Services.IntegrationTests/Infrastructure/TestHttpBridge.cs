using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Element.Services.IntegrationTests.Infrastructure;

/// <summary>
/// A service on a real loopback port that only exists inside the test, for the separate Node
/// order-service process to call: a .NET service in memory, or a stand-in for one that is not started.
/// </summary>
public sealed class TestHttpBridge : IAsyncDisposable
{
    private readonly WebApplication _app;

    /// <summary>The loopback URL the bridge listens on (random free port).</summary>
    public string BaseUrl => _app.Urls.Single();

    private TestHttpBridge(WebApplication app) => _app = app;

    /// <summary>Forwards every incoming GET to <paramref name="client"/> (status, content type and body).</summary>
    public static Task<TestHttpBridge> StartAsync(HttpClient client) => StartAsync(app => app.Run(async context =>
    {
        using var response = await client.GetAsync(
            context.Request.Path + context.Request.QueryString, context.RequestAborted);
        context.Response.StatusCode = (int)response.StatusCode;
        context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }));

    /// <summary>Stands in for inventory-service: <paramref name="availableGrams"/> of every element are on the shelf.</summary>
    public static Task<TestHttpBridge> StartInventoryAsync(decimal availableGrams) => StartAsync(app =>
        app.MapGet("/api/v1/stock/{symbol}", (string symbol) => new { symbol, availableGrams }));

    private static async Task<TestHttpBridge> StartAsync(Action<WebApplication> answer)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        answer(app);
        await app.StartAsync();
        return new TestHttpBridge(app);
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
