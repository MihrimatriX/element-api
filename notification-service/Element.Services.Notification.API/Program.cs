using Element.Services.Notification.API.Consumers;
using Element.Services.Notification.API.Monitoring;
using Element.Services.Notification.API.Webhooks;
using Element.Shared.Extensions;
using MassTransit;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Notification service host: consumes UpdateOrderStatusEvent and ElementPricesChangedEvent and fans them
// out as signed webhooks. It exposes no business HTTP API: only the standard /info and /health endpoints, and
// the count of messages parked in the broker's *_failed / *_error queues (finding 14).

var webhookTimeout = TimeSpan.FromSeconds(4);

// ~110s total: rides out identity-service still booting after a host reboot before the
// event is parked in notification-order-updates_error.
TimeSpan[] messageRetryIntervals =
[
    TimeSpan.FromSeconds(5),
    TimeSpan.FromSeconds(15),
    TimeSpan.FromSeconds(30),
    TimeSpan.FromSeconds(60),
];

// Bound shutdown under Docker's 10s SIGTERM->SIGKILL window; unacked messages return to the queue.
var busStopTimeout = TimeSpan.FromSeconds(8);

var builder = WebApplication.CreateBuilder(args);

builder.AddConsoleLogging("Element.Notification");
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<WebhookFanout>();

// Customer webhooks: no redirects, no proxy, and a connect callback that refuses private addresses.
builder.Services
    .AddHttpClient(WebhookFanout.PublicClientName, client => client.Timeout = webhookTimeout)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        // HttpClient.Timeout ends the request, not the connection attempt behind it: without this a hook on a
        // host that drops packets leaves a socket dialling for ~2 minutes per delivery.
        ConnectTimeout = webhookTimeout,
        ConnectCallback = WebhookFanout.ConnectPublicAsync,
    });
builder.Services.AddHttpClient(WebhookFanout.InternalClientName, client => client.Timeout = webhookTimeout);

// Parked messages: read from the RabbitMQ management API with the broker user this service already has.
builder.Services.AddHttpClient(ParkedMessageMonitor.ClientName,
    client => ParkedMessageMonitor.ConfigureClient(client, builder.Configuration));
builder.Services.AddSingleton<ParkedMessageMonitor>();

// AddMassTransit registers the "masstransit-bus" check: unhealthy until the receive endpoint is
// connected, healthy again after it reconnects. No extra AMQP connection per probe.
builder.Services.AddHealthChecks();

builder.Services.Configure<MassTransitHostOptions>(options => options.StopTimeout = busStopTimeout);
builder.Services.AddMassTransit(bus =>
{
    bus.AddConsumer<UpdateOrderStatusConsumer>();

    // One batch at a time: the next one waits in the queue and is merged into a single delivery.
    bus.AddConsumer<PriceUpdatesConsumer>(consumer => consumer.Options<BatchOptions>(batch => batch
        .SetMessageLimit(PriceUpdatesConsumer.BatchMessageLimit)
        .SetTimeLimit(PriceUpdatesConsumer.BatchTimeLimit)
        .SetConcurrencyLimit(1)));

    bus.UsingRabbitMq((context, rabbit) =>
    {
        rabbit.ConfigureRabbitMqHost(builder.Configuration);
        rabbit.UseMessageRetry(retry => retry.Intervals(messageRetryIntervals));

        rabbit.ReceiveEndpoint("notification-order-updates", endpoint =>
            endpoint.ConfigureConsumer<UpdateOrderStatusConsumer>(context));

        rabbit.ReceiveEndpoint(PriceUpdatesConsumer.QueueName, endpoint =>
        {
            // A batch is only as large as what the broker hands over unacknowledged.
            endpoint.PrefetchCount = PriceUpdatesConsumer.BatchMessageLimit * 2;
            // Changing this later means deleting the queue first: a broker refuses to redeclare one with other arguments.
            endpoint.SetQueueArgument("x-message-ttl", (int)PriceUpdatesConsumer.QueuedEventLifetime.TotalMilliseconds);
            endpoint.ConfigureConsumer<PriceUpdatesConsumer>(context);
        });
    });
});

var app = builder.Build();

app.UseRequestLogging();
app.MapStandardOpsEndpoints("Element.Notification");

// Both answer 503 while a message is parked or the broker cannot be asked, so an uptime monitor alerts on it.
// The detailed one names the queues and stays on the internal network; the gateway routes only the summary.
app.MapGet("/health/parked", async (ParkedMessageMonitor monitor, CancellationToken ct) =>
{
    var report = await monitor.ReadAsync(ct);
    return Results.Json(new
    {
        status = report.Status,
        parkedMessages = report.Total,
        checkedAt = report.CheckedAt,
        queues = report.Queues.Select(queue => new { name = queue.Name, messages = queue.Messages }),
    }, statusCode: StatusFor(report));
}).WithTags("Ops");

app.MapGet("/api/v1/status/messages", async (ParkedMessageMonitor monitor, CancellationToken ct) =>
{
    var report = await monitor.ReadAsync(ct);
    return Results.Json(new
    {
        status = report.Status,
        parkedMessages = report.Total,
        checkedAt = report.CheckedAt,
    }, statusCode: StatusFor(report));
}).WithTags("Ops");

try
{
    app.Run();
}
finally
{
    Serilog.Log.CloseAndFlush();
}

static int StatusFor(ParkedMessageReport report) =>
    report.Status == "ok" ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable;

/// <summary>Entry point type, kept public so test hosts can reference this assembly.</summary>
public partial class Program { }
