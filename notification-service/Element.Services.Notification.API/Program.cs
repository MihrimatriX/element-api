using Element.Services.Notification.API.Consumers;
using Element.Services.Notification.API.Infrastructure;
using Element.Services.Notification.API.Monitoring;
using Element.Shared.Extensions;
using MassTransit;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Notification service host: consumes UpdateOrderStatusEvent and ElementPricesChangedEvent and fans them
// out as signed webhooks. It exposes no business HTTP API: only the standard /info and /health endpoints, and
// the count of messages parked in the broker's *_failed / *_error queues (finding 14).

// ~110s total: rides out identity-service still booting after a host reboot before the
// event is parked in notification-order-updates_error.
TimeSpan[] messageRetryIntervals =
[
    TimeSpan.FromSeconds(5),
    TimeSpan.FromSeconds(15),
    TimeSpan.FromSeconds(30),
    TimeSpan.FromSeconds(60),
];

// Bound shutdown under Docker's 10s SIGTERM->SIGKILL window. A webhook attempt that is on its way (4s at most)
// may finish; then the consumers' tokens are cancelled and their unacked messages return to the queue.
var consumerStopTimeout = TimeSpan.FromSeconds(5);
var busStopTimeout = TimeSpan.FromSeconds(8);

var builder = WebApplication.CreateBuilder(args);

builder.AddConsoleLogging("Element.Notification");
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddWebhookDelivery(builder.Configuration);
builder.Services.AddParkedMessageMonitor(builder.Configuration);

// AddMassTransit registers the "masstransit-bus" check: unhealthy until the receive endpoint is
// connected, healthy again after it reconnects. No extra AMQP connection per probe.
builder.Services.AddHealthChecks();

builder.Services.Configure<MassTransitHostOptions>(options =>
{
    options.StopTimeout = busStopTimeout;
    options.ConsumerStopTimeout = consumerStopTimeout;
});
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

        rabbit.ReceiveEndpoint(UpdateOrderStatusConsumer.QueueName, endpoint =>
        {
            endpoint.PrefetchCount = UpdateOrderStatusConsumer.ConcurrentEvents;
            endpoint.ConfigureConsumer<UpdateOrderStatusConsumer>(context);
        });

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
app.MapParkedMessageEndpoints();

try
{
    app.Run();
}
finally
{
    Serilog.Log.CloseAndFlush();
}

/// <summary>Entry point type, kept public so test hosts can reference this assembly.</summary>
public partial class Program { }
