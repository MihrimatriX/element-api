using System.Text.Json;
using Element.Shared.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace Element.Services.UnitTests.Shared;

/// <summary>The last-resort handler answers real failures with a 500, a database that is away with a 503, and stays quiet when the client simply left.</summary>
public class ExceptionHandlingMiddlewareTests
{
    private static ExceptionHandlingMiddleware MiddlewareThatThrows(
        Exception exception, ILogger<ExceptionHandlingMiddleware>? logger = null, string environment = "Production") =>
        new(_ => throw exception, logger ?? NullLogger<ExceptionHandlingMiddleware>.Instance,
            Mock.Of<IHostEnvironment>(host => host.EnvironmentName == environment));

    [Fact]
    public async Task ClientThatHungUp_IsNotReportedAsAServerError()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };

        await MiddlewareThatThrows(new OperationCanceledException(aborted.Token)).InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status499ClientClosedRequest);
    }

    [Fact]
    public async Task RealFailure_StillAnswers500()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await MiddlewareThatThrows(new InvalidOperationException("boom")).InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
    }

    [Theory]
    [InlineData("Production", "An unexpected error occurred.")]
    [InlineData("Development", "password=hunter2")]
    public async Task Failure_IsAProblemNoCacheKeeps_AndSaysWhyOnlyInDevelopment(string environment, string detail)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/v1/orders";
        context.Response.Body = new MemoryStream();
        // An endpoint that promised a cacheable answer before it failed.
        context.Response.Headers.CacheControl = "public, max-age=3600";

        await MiddlewareThatThrows(new InvalidOperationException("password=hunter2"), environment: environment).InvokeAsync(context);

        context.Response.ContentType.Should().Be("application/problem+json");
        context.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        var problem = await ReadProblemAsync(context);
        problem.GetProperty("type").GetString().Should().Be("https://httpstatuses.com/500");
        problem.GetProperty("title").GetString().Should().Be("Internal Server Error");
        problem.GetProperty("status").GetInt32().Should().Be(500);
        problem.GetProperty("detail").GetString().Should().Be(detail);
        problem.GetProperty("instance").GetString().Should().Be("/api/v1/orders");
    }

    public static TheoryData<Exception> NotNow => new()
    {
        new NpgsqlException("Failed to connect", new System.Net.Sockets.SocketException()),
        new TimeoutException("The list of prices could not be read within 5 seconds."),
    };

    [Theory]
    [MemberData(nameof(NotNow))]
    public async Task ADatabaseThatIsAway_Answers503_AndSaysWhenToComeBack(Exception outage)
    {
        var logger = new Mock<ILogger<ExceptionHandlingMiddleware>>();
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await MiddlewareThatThrows(outage, logger.Object).InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        context.Response.Headers.RetryAfter.ToString().Should().Be("5");
        var problem = await ReadProblemAsync(context);
        problem.GetProperty("title").GetString().Should().Be("Service Unavailable");
        problem.GetProperty("detail").GetString().Should().Be("The data cannot be read or changed right now. Try again in a few seconds.");
        // Still a failure of ours: whoever runs the service has to see it.
        logger.Invocations.Should().Contain(call => call.Method.Name == nameof(ILogger.Log) && (LogLevel)call.Arguments[0] == LogLevel.Error);
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status413PayloadTooLarge)]
    public async Task RequestTheServerCannotRead_GetsItsOwnStatus_AndIsNotLoggedAsAnError(int status)
    {
        var logger = new Mock<ILogger<ExceptionHandlingMiddleware>>();
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        // What Kestrel throws while a body is read: cut off, or larger than allowed.
        await MiddlewareThatThrows(new BadHttpRequestException("The body cannot be read.", status), logger.Object).InvokeAsync(context);

        context.Response.StatusCode.Should().Be(status);
        (await ReadProblemAsync(context)).GetProperty("status").GetInt32().Should().Be(status);
        logger.Invocations.Should().NotContain(call => call.Method.Name == nameof(ILogger.Log) && (LogLevel)call.Arguments[0] >= LogLevel.Error);
    }

    private static async Task<JsonElement> ReadProblemAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(context.Response.Body);
        return problem.RootElement.Clone();
    }
}
