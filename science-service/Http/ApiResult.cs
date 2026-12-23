using System.Buffers;
using System.Text.Json;
using Element.Science.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace Element.Science.Http;

/// <summary>The response shapes every v2 endpoint uses: a cacheable body with an ETag, an uncached body, and an RFC 9457 problem.</summary>
public static class ApiResult
{
    /// <summary>Runs an endpoint; a query the catalogue refuses becomes a 400 with the reason.</summary>
    public static IActionResult Answer(HttpRequest request, Func<IActionResult> endpoint)
    {
        try
        {
            return endpoint();
        }
        catch (InvalidQueryException error)
        {
            return BadQuery(request, error.Message);
        }
    }

    /// <summary>A cacheable JSON body; property names become snake_case.</summary>
    public static IActionResult Json(object body) => Json(writer => JsonSerializer.Serialize(writer, body, JsonText.Options));

    /// <summary>A cacheable JSON body.</summary>
    public static IActionResult Json(Action<Utf8JsonWriter> write) => Utf8Answer.Json(write);

    /// <summary>A cacheable CSV body that opens in the browser and saves as <c>{name}.csv</c>.</summary>
    public static IActionResult Csv(HttpRequest request, string name, Action<IBufferWriter<byte>> write)
    {
        request.HttpContext.Response.Headers.ContentDisposition = $"inline; filename=\"{name}.csv\"";
        return new Utf8Answer("text/csv; charset=utf-8", write);
    }

    /// <summary>A JSON body that differs on every request, so no cache may keep it and it has no ETag.</summary>
    public static IActionResult Uncached(Action<Utf8JsonWriter> write) => Utf8Answer.Json(write, isFixed: false);

    /// <summary>The 400 of a query string that asks for something this API does not offer.</summary>
    public static IActionResult BadQuery(HttpRequest request, string detail) => Problem(request, 400, "Invalid scientific query", detail);

    /// <summary>An application/problem+json error that no cache may keep.</summary>
    public static IActionResult Problem(HttpRequest request, int status, string title, string detail)
    {
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return new ObjectResult(new ProblemDetails { Status = status, Title = title, Detail = detail, Instance = request.Path.Value })
        {
            StatusCode = status,
            ContentTypes = { "application/problem+json" },
        };
    }
}
