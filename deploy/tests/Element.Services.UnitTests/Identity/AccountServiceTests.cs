using Element.Services.Identity.Core.Application;
using FluentAssertions;

namespace Element.Services.UnitTests.Identity;

public class AccountServiceTests
{
    private readonly IdentityWorld _world = new();

    [Fact]
    public async Task One_address_gets_one_account()
    {
        (await RegisterAsync()).Should().BeOfType<RegistrationOutcome.Registered>();
        (await RegisterAsync()).Should().BeOfType<RegistrationOutcome.Invalid>().Which.Errors.Should().ContainSingle(error => error.Code == "DuplicateEmail");

        _world.Accounts.Stored.Values.Should().ContainSingle(account => account.CreatedAt == IdentityWorld.Start);
    }

    [Fact]
    public async Task Without_the_captcha_there_is_no_account()
    {
        _world.Captcha.Enabled = true;

        (await RegisterAsync()).Should().BeOfType<RegistrationOutcome.CaptchaRefused>();
        _world.Accounts.Stored.Should().BeEmpty();

        (await RegisterAsync("human")).Should().BeOfType<RegistrationOutcome.Registered>();
    }

    [Fact]
    public void Capabilities_follow_the_configuration()
    {
        _world.AccountService.Capabilities().Should().Be(new AccountCapabilities(Mail: true, Captcha: false));

        _world.Mail.Enabled = false;
        _world.Captcha.Enabled = true;
        _world.AccountService.Capabilities().Should().Be(new AccountCapabilities(Mail: false, Captcha: true));
    }

    [Fact]
    public async Task The_export_holds_the_owners_data_only()
    {
        var account = _world.Accounts.Add();
        _world.Learning.Achievements.Add("discovery:h2o");
        var (_, key) = _world.Keys.Store(account.Id);
        _world.Keys.Store(Guid.NewGuid());
        await _world.WebhookService.RegisterAsync(account.Id, account.SecurityStamp, "https://hooks.example.com/element", "s", ["price.updated"]);

        var export = await _world.AccountExportService.ExportAsync(account.Id);

        export!.Account.Should().Be(account);
        export.Achievements.Should().Equal("discovery:h2o");
        export.ApiKeys.Should().Equal(key);
        export.Webhooks.Should().ContainSingle();
        (await _world.AccountExportService.ExportAsync(Guid.NewGuid())).Should().BeNull();
    }

    private Task<RegistrationOutcome> RegisterAsync(string? captcha = null) =>
        _world.AccountService.RegisterAsync("ada@example.test", IdentityWorld.Password, "Ada", "Lovelace", captcha, CancellationToken.None);
}
