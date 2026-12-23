using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;
using Element.Science.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;

namespace Element.Science.Http;

/// <summary>
/// A 200 with a UTF-8 body. The body is written when MVC executes the result, and only when <see cref="FinishedAnswers"/> does
/// not have it already. The bytes that make the ETag are the bytes that are sent (before compression).
/// </summary>
/// <param name="contentType">Media type and charset.</param>
/// <param name="write">Writes the body.</param>
/// <param name="isFixed">
/// True when the address alone decides the body: it gets an ETag, may be cached for an hour and is shared. False for a random
/// record, which no cache may keep.
/// </param>
public sealed class Utf8Answer(string contentType, Action<IBufferWriter<byte>> write, bool isFixed = true) : IActionResult
{
    /// <summary>A JSON body.</summary>
    public static Utf8Answer Json(Action<Utf8JsonWriter> write, bool isFixed = true) => new("application/json; charset=utf-8", target =>
    {
        using var writer = new Utf8JsonWriter(target, new JsonWriterOptions { Encoder = JsonText.Options.Encoder });
        write(writer);
    }, isFixed);

    /// <summary>Sends the body, a 304 when If-None-Match already names it, or a 503 when there is no memory for it.</summary>
    public async Task ExecuteResultAsync(ActionContext context)
    {
        var (request, response, aborted) = (context.HttpContext.Request, context.HttpContext.Response, context.HttpContext.RequestAborted);
        response.ContentType = contentType; // decides whether compression applies
        var compression = Compression(context.HttpContext);
        var question = isFixed ? $"{compression?.EncodingName} {request.Path}{request.QueryString}" : context.HttpContext.TraceIdentifier;

        using var use = await context.HttpContext.RequestServices.GetRequiredService<FinishedAnswers>()
            .GetAsync(question, () => FinishedAnswer.Build(write, compression), aborted);
        if (use == null)
        {
            response.Clear(); // X-Total-Count and the like belong to the answer that is not sent
            await ServiceBusy.WriteAsync(context.HttpContext);
            return;
        }

        var answer = use.Answer;
        // The compression middleware would add this only while it writes a body itself.
        response.Headers.Vary = "Accept-Encoding";
        response.Headers.CacheControl = isFixed ? "public, max-age=3600" : "no-store";
        if (isFixed)
        {
            response.Headers.ETag = $"W/\"{answer.Hash}\"";
            if (HasThisVersion(request, answer.Hash))
            {
                response.ContentType = null;
                response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }
        }

        if (answer.Encoding != null)
            response.Headers.ContentEncoding = answer.Encoding; // the compression middleware leaves such an answer alone
        response.ContentLength = answer.Body.Content.Length;
        foreach (var block in answer.Body.Content)
            await response.Body.WriteAsync(block, aborted); // Kestrel sends none of it for HEAD
    }

    // What the middleware would choose, with the same providers, levels and media types.
    private static ICompressionProvider? Compression(HttpContext context)
    {
        var compression = context.RequestServices.GetRequiredService<IResponseCompressionProvider>();
        return compression.CheckRequestAcceptsCompression(context) && compression.ShouldCompressResponse(context)
            ? compression.GetCompressionProvider(context)
            : null;
    }

    private static bool HasThisVersion(HttpRequest request, string hash) => request.Headers.IfNoneMatch.ToString().Split(',')
        .Any(tag => tag.Trim() == "*" || tag.Trim().Replace("W/", "", StringComparison.Ordinal) == $"\"{hash}\"");
}
