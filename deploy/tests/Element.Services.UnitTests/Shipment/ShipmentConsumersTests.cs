using System.Collections.Concurrent;
using Element.Services.Shipment.Core.Application;
using Element.Services.Shipment.Core.Domain;
using Element.Services.Shipment.Infrastructure.Consumers;
using Element.Services.Shipment.Infrastructure.Data;
using Element.Shared.Events;
using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.UnitTests.Shipment;

/// <summary>What the service answers on the bus: the messages in and out, with the shipments kept in memory.</summary>
public class ShipmentConsumersTests
{
    /// <summary>What a test waits for ends far sooner. When it never would, the test fails instead of holding up the run.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly FakeShipments _shipments = new();
    private readonly Answers _answers = new();

    [Fact]
    public async Task ARequest_OpensTheShipment_AndAnswersWithItsTrackingNumber()
    {
        await using var bus = await StartAsync();
        var request = Request(grams: 25m);

        await bus.ConsumedAsync(request);

        var shipment = _shipments.Stored.Should().ContainSingle().Subject;
        shipment.Order.Should().Be(new PaidOrder(request.OrderId, Guid.Parse(request.CustomerId), "Au", 25m));
        _answers.Should().Equal(new ShipmentDispatchedEvent(request.OrderId, ((ShipmentOutcome.Shipped)shipment.Outcome).TrackingNumber.Value));
    }

    [Fact]
    public async Task ARepeatedRequest_IsAnsweredWithTheStoredDecision()
    {
        var (shipped, failed) = (Guid.NewGuid(), Guid.NewGuid());
        _shipments.Earlier[shipped] = new ShipmentOutcome.Shipped(TrackingNumber.Issued("TRK-FIRST"), DateTime.UtcNow);
        _shipments.Earlier[failed] = ShipmentOutcome.Failed.Earlier;
        await using var bus = await StartAsync();

        await bus.ConsumedAsync(new ShipmentRequestedEvent(shipped, Guid.NewGuid().ToString(), "Au", 25m));
        await bus.ConsumedAsync(new ShipmentRequestedEvent(failed, Guid.NewGuid().ToString(), "Au", 25m));

        _answers.Should().Equal(new ShipmentDispatchedEvent(shipped, "TRK-FIRST"), new ShipmentFailedEvent(failed, "Shipment previously failed"));
        _shipments.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData("demo", 25)]
    [InlineData("8d3f0b52-7d0c-4a55-9d3f-0b527d0c4a55", 0)]
    public async Task ARepeatedRequest_IsAnswered_EvenWhenItCouldNotBeOpenedToday(string customerId, decimal grams)
    {
        // Older versions took any customer id and any quantity; what they shipped stays shipped.
        var orderId = Guid.NewGuid();
        _shipments.Earlier[orderId] = new ShipmentOutcome.Shipped(TrackingNumber.Issued("TRK-OLD"), DateTime.UtcNow);
        await using var bus = await StartAsync();

        await bus.ConsumedAsync(new ShipmentRequestedEvent(orderId, customerId, "Au", grams));

        _answers.Should().Equal(new ShipmentDispatchedEvent(orderId, "TRK-OLD"));
    }

    [Fact]
    public async Task ARequestOverTheCarrierLimit_IsStoredAsFailed_AndAnsweredWithTheReason()
    {
        await using var bus = await StartAsync(limitGrams: 100m);
        var request = Request(grams: 150m);

        await bus.ConsumedAsync(request);

        _answers.Should().Equal(new ShipmentFailedEvent(request.OrderId, "Shipment rejected: quantity 150g exceeds carrier limit (100g)."));
        _shipments.Stored.Should().ContainSingle().Which.Outcome.Status.Should().Be("Failed");
    }

    [Theory]
    [InlineData("not-an-account-id", 25)]
    [InlineData("8d3f0b52-7d0c-4a55-9d3f-0b527d0c4a55", 0)]
    public async Task ARequestThatIsNoPaidOrder_Faults_SoItIsParkedInsteadOfShipped(string customerId, decimal grams)
    {
        await using var bus = await StartAsync();

        await bus.ConsumedAsync(new ShipmentRequestedEvent(Guid.NewGuid(), customerId, "Au", grams), fails: true);

        _shipments.Stored.Should().BeEmpty();
        _answers.Should().BeEmpty();
    }

    [Fact]
    public async Task ADeletedAccount_LosesItsShipments_AndTheSecondAnnouncementDoesNothing()
    {
        var gone = Stored();
        var kept = Stored();
        await using var bus = await StartAsync();

        await bus.ConsumedAsync(new UserDeletedEvent(gone.Order.CustomerId, DateTime.UtcNow));
        await bus.ConsumedAsync(new UserDeletedEvent(gone.Order.CustomerId, DateTime.UtcNow));

        _shipments.Stored.Should().Equal(kept);
    }

    [Fact]
    public void Migrations_MatchTheModel()
    {
        // Migrations here are hand-written; EF refuses to migrate when the snapshot drifts from the model.
        using var db = new ShipmentDbContext(new DbContextOptionsBuilder<ShipmentDbContext>()
            .UseNpgsql("Host=unused").Options);
        db.Database.HasPendingModelChanges().Should().BeFalse();
    }

    private static ShipmentRequestedEvent Request(decimal grams) => new(Guid.NewGuid(), Guid.NewGuid().ToString(), "Au", grams);

    private OrderShipment Stored()
    {
        var shipment = OrderShipment.Open(new PaidOrder(Guid.NewGuid(), Guid.NewGuid(), "Au", 25m), new CarrierLimit(0m), DateTime.UtcNow);
        _shipments.Stored.Add(shipment);
        return shipment;
    }

    private async Task<TestBus> StartAsync(decimal limitGrams = 0m)
    {
        var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IShipmentRepository>(_shipments)
            .AddSingleton(new CarrierLimit(limitGrams))
            .AddSingleton(TimeProvider.System)
            .AddScoped<ShipmentService>()
            .AddMassTransitTestHarness(bus =>
            {
                // A wait ends at once when its message is seen; the short default gives up too soon on a busy build machine.
                bus.SetTestTimeouts(testTimeout: Limit, testInactivityTimeout: Limit);
                bus.AddConsumer<ShipmentRequestedConsumer>();
                bus.AddConsumer<UserDeletedConsumer>();
            })
            .BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start().WaitAsync(Limit);
        harness.Bus.ConnectPublishObserver(_answers);
        return new TestBus(provider, harness);
    }

    /// <summary>The consumers on an in-memory bus.</summary>
    private sealed class TestBus(ServiceProvider provider, ITestHarness harness) : IAsyncDisposable
    {
        /// <summary>Sends <paramref name="message"/> and returns once it was consumed: without an error, or with one when it <paramref name="fails"/>.</summary>
        public async Task ConsumedAsync<T>(T message, bool fails = false)
            where T : class
        {
            var messageId = Guid.NewGuid();
            await harness.Bus.Publish(message, context => context.MessageId = messageId).WaitAsync(Limit);
            (await harness.Consumed.Any<T>(consumed => consumed.Context.MessageId == messageId && consumed.Exception is not null == fails).WaitAsync(Limit))
                .Should().BeTrue();
        }

        /// <summary>Stopping the bus waits for its consumers, also for one that never returns; hence the limit.</summary>
        public ValueTask DisposeAsync() => new(provider.DisposeAsync().AsTask().WaitAsync(Limit));
    }

    /// <summary>
    /// What the consumers published, in order; complete once the request counts as consumed. Reading it from the
    /// harness (Published.Select) waits for its timeout every time, and can block for ever when that timeout strikes.
    /// </summary>
    private sealed class Answers : ConcurrentQueue<object>, IPublishObserver
    {
        public Task PrePublish<T>(PublishContext<T> context) where T : class => Task.CompletedTask;

        public Task PostPublish<T>(PublishContext<T> context) where T : class
        {
            if (context.Message is ShipmentDispatchedEvent or ShipmentFailedEvent)
            {
                Enqueue(context.Message);
            }

            return Task.CompletedTask;
        }

        public Task PublishFault<T>(PublishContext<T> context, Exception exception) where T : class => Task.CompletedTask;
    }
}
