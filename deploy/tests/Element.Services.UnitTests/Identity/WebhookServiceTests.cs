using Element.Services.Identity.Core.Application;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

/// <summary>Who may register what, and which subscriptions notification-service is shown for an event.</summary>
public class WebhookServiceTests
{
    private const string Url = "https://hooks.example.com/element";
    private readonly IdentityWorld _world = new();

    [Fact]
    public async Task A_valid_subscription_is_stored_under_the_account_lock()
    {
        var account = _world.Accounts.Add();

        var outcome = await _world.WebhookService.RegisterAsync(account.Id, account.SecurityStamp, $" {Url} ", "s3cret", ["PRICE.updated"]);

        var subscription = outcome.Should().BeOfType<RegisterWebhookOutcome.Registered>().Which.Subscription;
        subscription.Url.Should().Be(Url);
        subscription.EventNames.Should().Equal("price.updated");
        _world.Webhooks.Stored.Should().Equal(subscription);
        _world.Journal.Should().Equal("begin", "lock", "commit");
    }

    [Theory]
    [InlineData(null, "s", "price.updated", typeof(RegisterWebhookOutcome.Incomplete))]
    [InlineData(Url, " ", "price.updated", typeof(RegisterWebhookOutcome.Incomplete))]
    [InlineData("https://127.0.0.1/hook", "s", "price.updated", typeof(RegisterWebhookOutcome.UnacceptableUrl))]
    [InlineData(Url, "s", "stock.updated", typeof(RegisterWebhookOutcome.NoSupportedEvent))]
    [InlineData(Url, "s", null, typeof(RegisterWebhookOutcome.NoSupportedEvent))]
    public async Task Anything_else_is_refused_before_the_database_is_asked(string? url, string? secret, string? eventName, Type refusal)
    {
        var account = _world.Accounts.Add();

        (await _world.WebhookService.RegisterAsync(account.Id, account.SecurityStamp, url, secret, [eventName])).Should().BeOfType(refusal);

        _world.Journal.Should().BeEmpty();
    }

    [Fact]
    public async Task The_eleventh_subscription_and_a_deleted_account_are_refused()
    {
        var account = _world.Accounts.Add();
        for (var hook = 0; hook < 10; hook++)
        {
            await _world.WebhookService.RegisterAsync(account.Id, account.SecurityStamp, Url, "s", ["price.updated"]);
        }

        (await _world.WebhookService.RegisterAsync(account.Id, account.SecurityStamp, Url, "s", ["price.updated"])).Should().BeOfType<RegisterWebhookOutcome.LimitReached>();
        (await _world.WebhookService.RegisterAsync(Guid.NewGuid(), account.SecurityStamp, Url, "s", ["price.updated"])).Should().BeOfType<RegisterWebhookOutcome.StaleSession>();
        _world.Webhooks.Stored.Should().HaveCount(10);
    }

    [Fact]
    public async Task A_session_from_before_the_new_password_registers_nothing()
    {
        var account = _world.Accounts.Add();
        _world.Accounts.WhileWaitingForTheLock = () => _world.Accounts.SetPassword(account.Id, "AnotherPassword2!");

        (await _world.WebhookService.RegisterAsync(account.Id, account.SecurityStamp, Url, "s", ["order.updated"]))
            .Should().BeOfType<RegisterWebhookOutcome.StaleSession>();

        _world.Webhooks.Stored.Should().BeEmpty();
        _world.Journal.Should().Equal("begin", "lock", "rollback");
    }

    [Theory]
    [InlineData("order.updated")]
    [InlineData(" ORDER.Updated ")]
    public async Task Order_updates_are_looked_up_for_one_customer_only(string eventName)
    {
        var customer = Guid.NewGuid();

        (await _world.WebhookService.PageForEventAsync(eventName, null, null, null)).Should().BeEmpty();
        (await _world.WebhookService.PageForEventAsync(eventName, Guid.Empty, null, null)).Should().BeEmpty();
        _world.Webhooks.Asked.Should().BeNull();

        await _world.WebhookService.PageForEventAsync(eventName, customer, null, null);
        _world.Webhooks.Asked.Should().Be(new IdentityWorld.PageAsked("order.updated", customer, null, 100));
    }

    [Fact]
    public async Task Price_updates_go_to_everyone_whatever_customer_is_named()
    {
        await _world.WebhookService.PageForEventAsync("Price.Updated", Guid.NewGuid(), null, null);

        _world.Webhooks.Asked.Should().Be(new IdentityWorld.PageAsked("price.updated", null, null, 100));
    }

    [Theory]
    [InlineData("order")]
    [InlineData("updated")]
    [InlineData("stock.updated")]
    public async Task An_event_that_does_not_exist_has_no_subscribers(string eventName)
    {
        (await _world.WebhookService.PageForEventAsync(eventName, Guid.NewGuid(), null, null)).Should().BeEmpty();

        _world.Webhooks.Asked.Should().BeNull();
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData(1, 1)]
    [InlineData(200, 200)]
    [InlineData(201, 200)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    public async Task A_page_has_between_one_and_two_hundred_rows(int? asked, int limit)
    {
        await _world.WebhookService.PageForEventAsync("price.updated", null, null, asked);

        _world.Webhooks.Asked!.Limit.Should().Be(limit);
    }
}
