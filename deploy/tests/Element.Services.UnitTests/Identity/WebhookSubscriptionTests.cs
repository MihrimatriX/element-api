using Element.Services.Identity.Core.Entities;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>Webhook rules that live on the entity: supported events, the per-account cap and a valid subscription on creation.</summary>
public class WebhookSubscriptionTests
{
    private static readonly DateTime Now = new(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly WebhookUrl Url = WebhookUrl.From("https://hooks.example.com/element")!;

    [Fact]
    public void Events_are_normalised_and_unknown_names_dropped()
    {
        var events = WebhookEvents.From([" PRICE.updated ", "price.updated", "order.updated", "stock.updated", null, ""]);

        events!.Names.Should().Equal("price.updated", "order.updated");
    }

    [Fact]
    public void Without_a_supported_event_there_is_nothing_to_subscribe_to()
    {
        WebhookEvents.From(null).Should().BeNull();
        WebhookEvents.From([]).Should().BeNull();
        WebhookEvents.From(["stock.updated", "order"]).Should().BeNull();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public void An_account_may_hold_at_most_ten_active_subscriptions(int active, bool allowed) =>
        WebhookSubscription.CanAddAnother(active).Should().Be(allowed);

    [Fact]
    public void Create_stores_an_active_subscription_in_the_form_notification_service_reads()
    {
        var userId = Guid.NewGuid();

        var subscription = WebhookSubscription.Create(
            userId, Url, "s3cret", WebhookEvents.From(["Order.Updated", "price.updated", "order.updated"])!, Now);

        subscription.Id.Should().NotBeEmpty();
        subscription.UserId.Should().Be(userId);
        subscription.Url.Should().Be("https://hooks.example.com/element");
        subscription.Secret.Should().Be("s3cret");
        subscription.Events.Should().Be("order.updated,price.updated");
        subscription.EventNames.Should().Equal("order.updated", "price.updated");
        subscription.CreatedAt.Should().Be(Now);
        subscription.IsActive.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Create_refuses_a_subscription_nobody_could_verify(string secret)
    {
        var create = () => WebhookSubscription.Create(Guid.NewGuid(), Url, secret, WebhookEvents.From(["order.updated"])!, Now);

        create.Should().Throw<ArgumentException>();
    }
}
