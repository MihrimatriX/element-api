using Element.Shared.Extensions;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Moq;

namespace Element.Services.UnitTests.Shared;

public class RabbitMqExtensionsTests
{
    /// <summary>
    /// A broker that freezes keeps its connections open, so only missing heartbeats give it away. At the client's
    /// default of 60 seconds a service would believe in a dead connection for up to two minutes.
    /// </summary>
    [Fact]
    public void ABrokerThatHasFallenSilent_IsNoticedWithinSeconds()
    {
        RabbitMqHostSettings? host = null;
        var bus = new Mock<IRabbitMqBusFactoryConfigurator>();
        bus.Setup(b => b.Host(It.IsAny<RabbitMqHostSettings>())).Callback<RabbitMqHostSettings>(settings => host = settings);

        bus.Object.ConfigureRabbitMqHost(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["RabbitMQ:Host"] = "broker" }).Build());

        host.Should().NotBeNull();
        host!.Host.Should().Be("broker");
        host.Heartbeat.Should().Be(TimeSpan.FromSeconds(10));
    }
}
