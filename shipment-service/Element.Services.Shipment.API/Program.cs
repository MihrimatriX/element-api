using System.Data;
using Element.Services.Shipment.API;
using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Core.Domain;
using Element.Services.Shipment.Infrastructure.Consumers;
using Element.Services.Shipment.Infrastructure.Data;
using Element.Shared.Extensions;
using Element.Shared.Messaging;
using Element.Shared.Middleware;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

// Shipment service host: consumes ShipmentRequestedEvent from the order saga and serves the shipment REST API.

const string DatabaseName = "element_shipment_db";
const string DevelopmentConnectionString =
    "Host=localhost;Port=5432;Database=element_shipment_db;Username=element_shipment;Password=dev-shipment-db-pass";
const int MessageRetryCount = 3;
var messageRetryInterval = TimeSpan.FromSeconds(5);
var outboxQueryDelay = TimeSpan.FromSeconds(1);

var builder = WebApplication.CreateBuilder(args);

builder.AddConsoleLogging("Element.Shipment");

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? DevelopmentConnectionString;
builder.Services.AddDbContext<ShipmentDbContext>(options => options.UseNpgsql(connectionString));

// The carrier refuses orders from this many grams on; 0 (the default) means it takes every order.
builder.Services.AddSingleton(new CarrierLimit(builder.Configuration.GetValue("Shipment:FailQuantityGte", 0m)));
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<IShipmentRepository, EfShipmentRepository>();
builder.Services.AddScoped<IShipmentQueries, EfShipmentQueries>();
builder.Services.AddScoped<ShipmentService>();

builder.Services.AddMassTransit(bus =>
{
    bus.AddConsumer<ShipmentRequestedConsumer>();
    bus.AddConsumer<UserDeletedConsumer>();

    // Transactional outbox (ADR 0003): the saga reply is a row committed with the shipment and sent afterwards.
    bus.AddEntityFrameworkOutbox<ShipmentDbContext>(outbox =>
    {
        outbox.UsePostgres();
        outbox.IsolationLevel = IsolationLevel.ReadCommitted;
        outbox.QueryDelay = outboxQueryDelay;
    });

    bus.UsingRabbitMq((context, rabbit) =>
    {
        rabbit.ConfigureRabbitMqHost(builder.Configuration);
        rabbit.UseMessageRetry(retry =>
        {
            retry.Interval(MessageRetryCount, messageRetryInterval);
            retry.Ignore<ArgumentException>(); // a request that is no paid order now is none in five seconds either
        });

        rabbit.ReceiveEndpoint(ShipmentRequestedConsumer.QueueName, endpoint =>
        {
            endpoint.KeepMessagesDuringDatabaseOutage();
            // Inbox: a redelivered message id is skipped; shipment row + inbox + reply commit in one transaction.
            endpoint.UseEntityFrameworkOutbox<ShipmentDbContext>(context);
            endpoint.ConfigureConsumer<ShipmentRequestedConsumer>(context);
        });

        // Account deletions from identity-service: the shipments of that customer go. No inbox here:
        // the consumer publishes nothing, and deleting what is already gone does nothing.
        rabbit.ReceiveEndpoint(UserDeletedConsumer.QueueName, endpoint =>
        {
            endpoint.KeepMessagesDuringDatabaseOutage();
            endpoint.ConfigureConsumer<UserDeletedConsumer>(context);
        });
    });
});

builder.Services.AddShipmentHttpApi();

// RabbitMQ: AddMassTransit registers "masstransit-bus" (Unhealthy/503 until the receive endpoints
// are connected, Healthy again after reconnect) — no extra AMQP connection per probe.
builder.Services.AddHealthChecks()
    .AddNpgSql(connectionString, name: "PostgreSQL");

var app = builder.Build();

app.UseRequestLogging();
app.UseGlobalExceptionHandling();
app.MapControllers();
app.MapStandardOpsEndpoints("Element.Shipment", new Dictionary<string, string>
{
    ["shipments"] = "/api/v1/shipments",
});

app.MapGet("/", () => Results.Redirect("/info"));

try
{
    // Inside try: a DB that never comes up logs Fatal and exits 1 (restart policy) instead of aborting (exit 134).
    await app.ApplyDatabaseAsync<ShipmentDbContext>(DatabaseName);
    app.Run();
}
catch (Exception ex)
{
    Serilog.Log.Fatal(ex, "Host terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    Serilog.Log.CloseAndFlush();
}

/// <summary>Entry point type, kept public so test hosts can reference this assembly.</summary>
public partial class Program { }
