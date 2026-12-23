using System.Collections.Concurrent;
using System.Net;
using Element.Science.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Element.Science.Tests;

/// <summary>
/// The service on a real socket, without the per-IP limit. The in-memory test server sends bodies for HEAD and never adds a
/// Server header, so what Kestrel does with both can only be seen here. Has <see cref="CrashController"/> as well.
/// </summary>
public sealed class KestrelHost : WebApplicationFactory<Program>
{
    private IHost? _kestrel;

    /// <summary>What the service may carry; the real numbers unless a test needs small ones.</summary>
    public ServiceCapacity Capacity { get; init; } = new();

    /// <summary>0 means behind the gateway: no limit per address.</summary>
    public int RequestsPerMinute { get; init; }

    /// <summary>A folder with a site, or null for the API alone.</summary>
    public string? WebRoot { get; init; }

    /// <summary>Sees every request on the socket when the service has finished with it.</summary>
    public Action<HttpContext>? Finished { get; init; }

    /// <summary>What the service has logged as an error or worse.</summary>
    public ConcurrentQueue<string> Errors { get; } = [];

    /// <summary>The services of the host on the socket.</summary>
    public override IServiceProvider Services
    {
        get
        {
            _ = Address;
            return _kestrel!.Services;
        }
    }

    /// <summary>Where the service listens; a free port of this machine.</summary>
    public Uri Address
    {
        get
        {
            // Starts both hosts. CreateClient() would too, but it could reach the in-memory server before that one is up.
            _ = base.Services;
            return new Uri(_kestrel!.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Api:RequestsPerMinute", RequestsPerMinute.ToString())
            .ConfigureTestServices(services => services
                .AddSingleton(Capacity)
                .AddSingleton<IStartupFilter>(new Outermost(Finished))
                .AddSingleton<ILoggerProvider>(new ErrorLog(Errors))
                .AddControllers().AddApplicationPart(typeof(CrashController).Assembly));
        if (WebRoot != null)
            builder.UseWebRoot(WebRoot);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // The base class insists on an in-memory server; the same builder then builds a second host, with Kestrel.
        var inMemory = builder.Build();
        builder.ConfigureWebHost(web => web.UseKestrel(options => options.Listen(IPAddress.Loopback, 0)));
        _kestrel = builder.Build();
        _kestrel.Start();
        inMemory.Start();
        return inMemory;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _kestrel?.Dispose();
        base.Dispose(disposing);
    }

    private sealed class ErrorLog(ConcurrentQueue<string> errors) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                errors.Enqueue($"{formatter(state, exception)} {exception}");
        }

        public void Dispose()
        {
        }
    }

    private sealed class Outermost(Action<HttpContext>? finished) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, inner) =>
            {
                await inner(context);
                finished?.Invoke(context);
            });
            next(app);
        };
    }
}
