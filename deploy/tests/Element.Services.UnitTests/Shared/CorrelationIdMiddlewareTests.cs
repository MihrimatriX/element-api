using Element.Shared.Extensions;
using Element.Shared.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Element.Services.UnitTests.Shared;

/// <summary>One id follows a request through the gateway, the service behind it and their logs.</summary>
public class CorrelationIdMiddlewareTests
{
    [Fact]
    public async Task Invoke_MintsRequestId_WhenMissing()
    {
        var forwardedId = await ForwardedIdAsync(_ => { });

        forwardedId.Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Theory]
    [InlineData("X-Request-Id", "client-trace-abc", "client-trace-abc")]
    [InlineData("X-Request-Id", "  spaced ", "spaced")]
    [InlineData("X-Correlation-Id", "legacy-7", "legacy-7")]
    public async Task Invoke_PreservesIncomingRequestId(string header, string sent, string kept)
    {
        (await ForwardedIdAsync(request => request.Headers[header] = sent)).Should().Be(kept);
    }

    [Theory]
    [InlineData("iz-é")]
    [InlineData("tab\tinside")]
    [InlineData("   ")]
    public async Task Invoke_ReplacesAnId_ThatAResponseHeaderCannotCarry(string sent)
    {
        // Kestrel throws when such a value is written to a response header: the caller would get a 500 for a good request.
        (await ForwardedIdAsync(request => request.Headers["X-Request-Id"] = sent)).Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public async Task Invoke_CapsALongId()
    {
        (await ForwardedIdAsync(request => request.Headers["X-Request-Id"] = new string('x', 500))).Should().Be(new string('x', 128));
    }

    [Fact]
    public async Task EveryLogLineOfTheRequest_CarriesTheId_AlsoTheOnesAServiceWritesItself()
    {
        var sink = new CollectingSink();
        await using var logger = new LoggerConfiguration().Enrich.FromLogContext().WriteTo.Sink(sink).CreateLogger();
        // The factory UseSerilog registers in AddConsoleLogging.
        await using var services = new ServiceCollection().AddLogging().AddSerilog(logger).BuildServiceProvider();
        var pipeline = new ApplicationBuilder(services);
        pipeline.UseMiddleware<CorrelationIdMiddleware>();
        pipeline.Run(context =>
        {
            services.GetRequiredService<ILogger<CorrelationIdMiddlewareTests>>().LogError("Unhandled exception");
            logger.Information("HTTP GET responded");
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Request-Id"] = "trace-42";

        // ASP.NET opens this scope around every request, with an id of Kestrel's own under the same name.
        using (services.GetRequiredService<ILogger<CorrelationIdMiddlewareTests>>()
            .BeginScope(new KeyValuePair<string, object>[] { new("RequestId", "0HNR0HEI1GNKH:00000001") }))
        {
            await pipeline.Build()(context);
        }

        sink.Events.Should().HaveCount(2);
        sink.Events.Should().OnlyContain(line => ((ScalarValue)line.Properties["RequestId"]).Value!.Equals("trace-42"));
    }

    [Fact]
    public async Task UseRequestLogging_GivesTheRequestAnId_InEveryService()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSerilog(Logger.None);
        await using var app = builder.Build();
        app.UseRequestLogging();
        string? seen = null;
        app.Run(context =>
        {
            seen = context.Request.Headers["X-Request-Id"];
            return Task.CompletedTask;
        });

        await ((IApplicationBuilder)app).Build()(new DefaultHttpContext { RequestServices = app.Services });

        seen.Should().MatchRegex("^[0-9a-f]{32}$");
    }

    private static async Task<string?> ForwardedIdAsync(Action<HttpRequest> arrange)
    {
        var context = new DefaultHttpContext();
        arrange(context.Request);
        string? forwardedId = null;
        var middleware = new CorrelationIdMiddleware(forwardedContext =>
        {
            forwardedId = forwardedContext.Request.Headers[CorrelationIdMiddleware.HeaderName].ToString();
            return Task.CompletedTask;
        }, NullLogger<CorrelationIdMiddleware>.Instance);

        await middleware.InvokeAsync(context);
        return forwardedId;
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
