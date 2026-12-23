using System.Text;
using System.Text.Json.Nodes;
using Element.Science.Catalog;
using Element.Science.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Science.Tests;

/// <summary>The real data for tests that call the engine without a host, and what an answer would send.</summary>
internal static class Snapshots
{
    public static readonly ScienceData Data = new();

    public static ScientificCatalog Elements => Data.Elements;

    public static ScientificCatalog Compounds => Data.Compounds;

    /// <summary>A second catalog of the same records that no other test has touched.</summary>
    public static ScientificCatalog FreshElements() => new ScienceData().Elements;

    /// <summary>The body of a 200, as text.</summary>
    public static string Body(IActionResult result) => Encoding.UTF8.GetString(Bytes(result));

    /// <summary>The body of a 200, as JSON.</summary>
    public static JsonNode Json(IActionResult result) => JsonNode.Parse(Bytes(result))!;

    private static byte[] Bytes(IActionResult result)
    {
        using var body = new MemoryStream();
        var response = Send(Assert.IsType<Utf8Answer>(result), body, new ServiceCapacity());
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(body.Length, response.ContentLength);
        return body.ToArray();
    }

    /// <summary>Executes an answer with nothing around it but the services it needs.</summary>
    public static HttpResponse Send(IActionResult answer, Stream body, ServiceCapacity capacity, string ifNoneMatch = "")
    {
        using var services = new ServiceCollection().AddLogging().AddResponseCompression()
            .AddSingleton(capacity).AddSingleton<FinishedAnswers>().BuildServiceProvider();
        var context = new DefaultHttpContext { Response = { Body = body }, RequestServices = services };
        context.Request.Headers.IfNoneMatch = ifNoneMatch;
        answer.ExecuteResultAsync(new ActionContext { HttpContext = context }).GetAwaiter().GetResult();
        return context.Response;
    }
}
