using System.Data;
using System.Reflection;
using Element.Services.Element.API;
using Element.Services.Element.Infrastructure.Inventory;
using Element.Services.Element.Infrastructure.Messaging.Consumers;
using Element.Services.Element.Infrastructure.Persistence;
using Element.Services.Element.Infrastructure.Services;
using Element.Shared.Extensions;
using Element.Shared.Middleware;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.OpenApi.Models;
using Serilog;

// Catalogue service: element reference data (v1 + scientific v2), simulated KREDI prices,
// categories and statistics. Stock is owned by inventory-service; this service shows a copy of it.

const int MessageRetryCount = 3;
var messageRetryInterval = TimeSpan.FromSeconds(5);
var outboxQueryDelay = TimeSpan.FromSeconds(1);
var inventoryTimeout = TimeSpan.FromSeconds(10);

var builder = WebApplication.CreateBuilder(args);

builder.AddConsoleLogging("Element.Service");

builder.Services.AddDbContext<ElementDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"))
        .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning)));

// ponytail: in-process only (no Redis): a 5 s catalogue snapshot + market board shared by all anonymous readers
// (see EfElementRepository.SnapshotTtl). Per replica; move to a distributed cache only if replicas multiply.
builder.Services.AddMemoryCache();

builder.Services.Configure<MarketOptions>(builder.Configuration.GetSection(MarketOptions.SectionName));
builder.Services.AddScoped<EfElementRepository>();

builder.Services.AddMassTransit(bus =>
{
    // Stock reserve/release/fulfill owned by inventory-service. Catalog keeps price nudges
    // and copies the stock levels inventory announces.
    bus.AddConsumer<OrderCompletedConsumer>();
    bus.AddConsumer<ElementSoldConsumer>();
    bus.AddConsumer<StockLevelsChangedConsumer>();

    // Transactional outbox (ADR 0003): events are rows committed with the price change, and a delivery
    // service sends them afterwards. UseBusOutbox covers publishes outside consumers (PriceSimulator).
    bus.AddEntityFrameworkOutbox<ElementDbContext>(outbox =>
    {
        outbox.UsePostgres();
        outbox.UseBusOutbox();
        // Consumers lock the element row themselves (FOR UPDATE), so read committed is enough.
        outbox.IsolationLevel = IsolationLevel.ReadCommitted;
        outbox.QueryDelay = outboxQueryDelay;
    });

    // Inbox on every consumer endpoint: a redelivered message id is skipped, and each delivery runs in one
    // transaction that MassTransit commits after the consumer returns (state + inbox + outbox together).
    bus.AddConfigureEndpointsCallback((context, _, endpoint) =>
        endpoint.UseEntityFrameworkOutbox<ElementDbContext>(context));

    bus.UsingRabbitMq((context, rabbit) =>
    {
        rabbit.ConfigureRabbitMqHost(builder.Configuration);
        rabbit.UseMessageRetry(retry => retry.Interval(MessageRetryCount, messageRetryInterval));
        rabbit.ConfigureEndpoints(context);
    });
});

if (builder.Configuration.GetValue("PriceSimulator:Enabled", true))
{
    builder.Services.AddHostedService<PriceSimulator>();
}

builder.Services.AddHostedService<ElementDetailSeeder>();

// The whole shelf is read from inventory-service at startup and every few minutes; events cover the time
// between. An empty Inventory:BaseUrl switches the read off (tests, or running the catalogue on its own).
var inventoryBaseUrl = builder.Configuration["Inventory:BaseUrl"];
if (!string.IsNullOrWhiteSpace(inventoryBaseUrl))
{
    builder.Services.AddHttpClient<InventoryStockClient>(client =>
    {
        client.BaseAddress = new Uri(inventoryBaseUrl.TrimEnd('/') + "/");
        client.Timeout = inventoryTimeout;
    });
    builder.Services.AddHostedService<StockShelfSync>();
}

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(swagger =>
{
    swagger.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Element API",
        Version = "v1",
        Description = "Free, open API for chemical elements data, market prices, and periodic table categories. Like SWAPI/Rick & Morty API, but for Chemistry!",
    });

    var xmlDocFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlDocPath = Path.Combine(AppContext.BaseDirectory, xmlDocFile);
    if (File.Exists(xmlDocPath))
    {
        swagger.IncludeXmlComments(xmlDocPath);
    }
});

var healthCheckConnectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? "";
builder.Services.AddHealthChecks()
    .AddNpgSql(healthCheckConnectionString, name: "PostgreSQL");

var app = builder.Build();

// Swagger is always available for this open public API
app.UseSwagger();
app.UseSwaggerUI(swaggerUi =>
{
    swaggerUi.SwaggerEndpoint("/swagger/v1/swagger.json", "Element API v1");
    swaggerUi.DocumentTitle = "Element API Documentation";
});

app.UseRequestLogging();
app.UseGlobalExceptionHandling();
app.UseAuthorization();
app.MapControllers();
app.MapStandardOpsEndpoints("Element.Catalog", new Dictionary<string, string>
{
    ["api"] = "/api/v1",
    ["swagger"] = "/swagger"
});

try
{
    await app.ApplyDatabaseAsync<ElementDbContext>("element_market_db");
    Log.Information("Starting Element Service API...");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
    Environment.ExitCode = 1; // swallowed exception would otherwise exit 0
}
finally
{
    Log.CloseAndFlush();
}

/// <summary>Entry point type; public so integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program { }
