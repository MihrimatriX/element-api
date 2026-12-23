using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Yarp.ReverseProxy.Forwarder;
using IConnectionMultiplexer = StackExchange.Redis.IConnectionMultiplexer;

namespace Element.Gateway.Tests;

/// <summary>
/// The gateway on a real socket, with one backend that remembers what reached it. The in-memory test server has no
/// limits and invents the Host of a request, so what Kestrel does with both can only be seen here.
/// </summary>
public sealed class KestrelGateway : WebApplicationFactory<Program>
{
    /// <summary>A path whose answer never ends, so that it stays open however much the sockets in between buffer.</summary>
    internal const string EndlessPath = "/api/v2/endless";

    private readonly Backend _backend = new();
    private IHost? _kestrel;

    /// <summary>Where the gateway listens; a free port of this machine.</summary>
    public Uri Address
    {
        get
        {
            _ = Services; // starts both hosts; only Kestrel is certain to listen by now, so no client of the other one
            return new Uri(_kestrel!.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        }
    }

    /// <summary>How long science-service, or the client that reads its answer, may stand still; null for the shipped limit.</summary>
    public string? ScienceSilence { get; init; }

    /// <summary>A real address for science-service, in place of the backend that remembers.</summary>
    public string? ScienceAddress { get; init; }

    /// <summary>The headers of the last request that reached a backend.</summary>
    internal IReadOnlyDictionary<string, string> Forwarded => _backend.Headers;

    /// <summary>How many bytes of the last body a backend could read to its end; null when it broke off.</summary>
    internal long? ForwardedBytes => _backend.BodyBytes;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (ScienceSilence is not null)
            builder.UseSetting("ReverseProxy:Clusters:science-cluster:HttpRequest:ActivityTimeout", ScienceSilence);
        if (ScienceAddress is not null)
            builder.UseSetting("ReverseProxy:Clusters:science-cluster:Destinations:destination1:Address", ScienceAddress);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
            if (ScienceAddress is null)
                services.AddSingleton<IForwarderHttpClientFactory>(_backend);
        });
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

    private sealed class Backend : HttpMessageHandler, IForwarderHttpClientFactory
    {
        public IReadOnlyDictionary<string, string> Headers { get; private set; } = new Dictionary<string, string>();

        public long? BodyBytes { get; private set; }

        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(", ", header.Value), StringComparer.OrdinalIgnoreCase);
            BodyBytes = null;
            if (request.Content is not null)
            {
                using var body = new MemoryStream();
                await request.Content.CopyToAsync(body, cancellationToken);
                BodyBytes = body.Length;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath == EndlessPath ? new StreamContent(new Endless()) : new ByteArrayContent([]),
            };
        }
    }

    /// <summary>
    /// Data at the pace of a network. Without the pause an answer whose client has left is a loop that never gives up
    /// its thread, and forty of them keep a small machine from ever noticing that the client left.
    /// </summary>
    private sealed class Endless : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(1, cancellationToken);
            return buffer.Length;
        }
    }
}
