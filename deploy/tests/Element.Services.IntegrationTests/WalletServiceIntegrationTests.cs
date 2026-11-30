using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.Identity.API.Controllers;
using Element.Services.Identity.Core.DTOs;
using Element.Services.IntegrationTests.Infrastructure;
using Element.Shared.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The real Java wallet-service in a container: welcome grant, once-per-order debit, desk-sell limits,
/// and the wallet of an account that the real identity-service deletes. The order saga is not running,
/// so the test publishes its PaymentRequestedEvent itself.
/// </summary>
[Trait("Category", "Integration")]
public class WalletServiceIntegrationTests : IClassFixture<WalletServiceContainers>
{
    private const decimal DebitAmount = 10;
    private const string Password = "Password1!";
    private const string IdentityDatabase = "element_identity_db";
    private const string WalletDatabase = "element_wallet_db";
    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(30);

    private readonly WalletServiceContainers _wallet;

    public WalletServiceIntegrationTests(WalletServiceContainers wallet)
    {
        _wallet = wallet;
    }

    [Fact]
    public async Task WalletDebit_IsIdempotent_AndSellRejectsOverHolding()
    {
        var userId = Guid.NewGuid();
        using var client = _wallet.CreateClient(userId);

        // The first wallet read creates the account with the welcome grant.
        Assert.Equal(WalletServiceContainers.WelcomeGrant, await GetBalanceAsync(client));

        // The same payment request delivered twice (a saga retry gets a new message id) must only charge once.
        var orderId = Guid.NewGuid();
        var payment = new { orderId, customerId = userId, amount = DebitAmount, elementSymbol = "AU", quantity = 1 };
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRequestedEvent), payment);
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRequestedEvent), payment);
        await WaitForProcessedDeliveriesAsync(orderId, expected: 2);
        Assert.Equal(WalletServiceContainers.WelcomeGrant - DebitAmount, await GetBalanceAsync(client));

        // The user holds no gold, so selling 50 g must be rejected for that reason (the stub catalog supplies the bid).
        var sell = await client.PostAsJsonAsync("/api/v1/desk/sell", new { symbol = "Au", grams = 50 });
        var error = await ProblemAssert.IsProblemWithLegacyMemberAsync(sell, HttpStatusCode.BadRequest, "error");
        Assert.Equal("no_holding", error.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task DeletedAccount_LosesItsWallet_WhenIdentityServiceAnnouncesIt()
    {
        // identity-service runs on the broker the wallet container listens on, so the Java listener reads
        // the UserDeletedEvent that MassTransit really publishes, not an envelope a test wrote by hand.
        await using var identity = CreateIdentityFactory();
        var accounts = identity.CreateClient();
        var (userId, token) = await RegisterAsync(accounts);
        var (bystanderId, _) = await RegisterAsync(accounts);
        foreach (var owner in new[] { userId, bystanderId })
        {
            // The first wallet read creates the wallet and writes the welcome grant to the ledger.
            using var client = _wallet.CreateClient(owner);
            Assert.Equal(WalletServiceContainers.WelcomeGrant, await GetBalanceAsync(client));
            Assert.True(await WalletRowsOfAsync(owner) >= 2, "a new wallet has a wallet row and a ledger row");
        }

        (await DeleteAccountAsync(accounts, token)).EnsureSuccessStatusCode();

        await BrokerSpy.UntilAsync(async () => await WalletRowsOfAsync(userId) == 0,
            DeliveryTimeout, "the deleted account's wallet and ledger removed");
        Assert.True(await WalletRowsOfAsync(bystanderId) >= 2, "the other account keeps its wallet");
    }

    private static async Task<decimal> GetBalanceAsync(HttpClient client)
    {
        var wallet = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/wallet");
        return wallet.GetProperty("balanceElx").GetDecimal();
    }

    /// <summary>Rows that name <paramref name="userId"/> in the wallet database: wallet, holdings and ledger.</summary>
    private async Task<long> WalletRowsOfAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(
            IntegrationTestSettings.BuildPostgresConnection(_wallet.Infrastructure, WalletDatabase));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM wallets WHERE user_id = @id)
                 + (SELECT count(*) FROM holdings WHERE user_id = @id)
                 + (SELECT count(*) FROM ledger WHERE user_id = @id)
            """, connection);
        command.Parameters.AddWithValue("id", userId);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    /// <summary>identity-service on the Postgres and RabbitMQ containers the wallet uses.</summary>
    private WebApplicationFactory<AuthController> CreateIdentityFactory() =>
        new WebApplicationFactory<AuthController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", IdentityConnectionString);
            builder.UseSetting("JwtSettings:Secret", "IntegrationTestSecretKey_Minimum32Chars!");
            IntegrationTestSettings.RabbitMqSettings(_wallet.Infrastructure)(builder);
        });

    private string IdentityConnectionString =>
        IntegrationTestSettings.BuildPostgresConnection(_wallet.Infrastructure, IdentityDatabase);

    /// <summary>Registers an account and signs it in; the id is read from the identity database.</summary>
    private async Task<(Guid UserId, string Token)> RegisterAsync(HttpClient client)
    {
        var email = $"wallet-erase-{Guid.NewGuid():N}@test.local";
        (await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, Password, "Test", "User"))).EnsureSuccessStatusCode();
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<AuthResponse>())!.Token;

        await using var connection = new NpgsqlConnection(IdentityConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT \"Id\" FROM \"AspNetUsers\" WHERE \"Email\" = @email", connection);
        command.Parameters.AddWithValue("email", email);
        return ((Guid)(await command.ExecuteScalarAsync())!, token);
    }

    private static Task<HttpResponseMessage> DeleteAccountAsync(HttpClient client, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/delete")
        {
            Content = JsonContent.Create(new { password = Password, confirmation = "HESABIMI SİL" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    /// <summary>
    /// Waits until wallet-service has handled <paramref name="expected"/> deliveries for the order.
    /// Each delivery is marked in processed_messages in the same transaction as its ledger work.
    /// </summary>
    private async Task WaitForProcessedDeliveriesAsync(Guid orderId, int expected)
    {
        await using var connection = new NpgsqlConnection(
            IntegrationTestSettings.BuildPostgresConnection(_wallet.Infrastructure, "element_wallet_db"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM processed_messages WHERE order_id = @id", connection);
        command.Parameters.AddWithValue("id", orderId);

        var deadline = DateTime.UtcNow.Add(DeliveryTimeout);
        long processed = 0;
        while (DateTime.UtcNow < deadline)
        {
            processed = (long)(await command.ExecuteScalarAsync())!;
            if (processed >= expected)
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        Assert.Fail($"wallet-service handled {processed} of {expected} PaymentRequestedEvent deliveries in time.");
    }
}
