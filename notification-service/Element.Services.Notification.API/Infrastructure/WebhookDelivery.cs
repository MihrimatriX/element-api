using Element.Services.Notification.API.Application;
using Element.Services.Notification.API.Domain;

namespace Element.Services.Notification.API.Infrastructure;

/// <summary>Puts the webhook delivery together: the use cases, their ports and the two HTTP clients behind them.</summary>
public static class WebhookDelivery
{
    /// <summary>One request: a customer's endpoint, or one page from identity-service.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);

    private const string DefaultIdentityUrl = "http://localhost:5001";
    private const string InternalApiKey = "INTERNAL_API_KEY";

    public static IServiceCollection AddWebhookDelivery(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(HttpWebhookSender.ClientName, client => client.Timeout = RequestTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => CustomerHandler(PublicOnlyConnector.Network));
        services.AddHttpClient(IdentitySubscriptionDirectory.ClientName, client =>
        {
            client.BaseAddress = new Uri((configuration["IdentityServiceInternalUrl"] ?? DefaultIdentityUrl).TrimEnd('/') + "/");
            client.DefaultRequestHeaders.TryAddWithoutValidation(InternalApiKey, configuration[InternalApiKey] ?? "");
            client.Timeout = RequestTimeout;
        })
            // The request carries the internal key: straight to identity-service, not through a proxy or a redirect.
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });

        services.AddSingleton<ISubscriptionDirectory, IdentitySubscriptionDirectory>();
        services.AddSingleton<IWebhookSender, HttpWebhookSender>();
        services.AddTransient<HookCoolOff>(); // one for each of the two fan-outs, which live as long as the service
        services.AddSingleton<CustomerFanout>();
        services.AddSingleton<BroadcastFanout>();
        return services;
    }

    /// <summary>
    /// The handler that talks to customers' servers. It follows no redirect and uses no proxy: either one would
    /// send the request somewhere <paramref name="connector"/> did not check.
    /// </summary>
    public static SocketsHttpHandler CustomerHandler(PublicOnlyConnector connector) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        // HttpClient.Timeout ends the request, not the connection attempt behind it: without this a hook on a
        // host that drops packets leaves a socket dialling for ~2 minutes per delivery.
        ConnectTimeout = RequestTimeout,
        ConnectCallback = (context, ct) => connector.ConnectAsync(context.DnsEndPoint, ct),
    };
}
