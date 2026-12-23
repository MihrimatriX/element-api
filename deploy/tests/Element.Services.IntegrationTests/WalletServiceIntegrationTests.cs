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
/// The real Java wallet-service in a container: welcome grant, once-per-order debit and delivery, desk-sell
/// limits and retries, the ledger a user reads, and the wallet of an account that the real identity-service deletes.
/// The order saga is not running, so the tests publish its payment events themselves.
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
    public async Task DeliveredGrams_AreCreditedOnce_AndAKeyedSaleIsMadeOnce()
    {
        var userId = Guid.NewGuid();
        using var client = _wallet.CreateClient(userId);
        // Order-service reads the balance before it accepts an order, which opens the wallet; an event never does.
        Assert.Equal(WalletServiceContainers.WelcomeGrant, await GetBalanceAsync(client));
        var orderId = Guid.NewGuid();
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRequestedEvent),
            new { orderId, customerId = userId, amount = DebitAmount, elementSymbol = "AU", quantity = 2 });
        await WaitForProcessedDeliveriesAsync(orderId, expected: 1);

        // The same delivery announced again under a new message id must not put the grams in twice.
        var delivered = new { orderId, customerId = userId, elementSymbol = "AU", quantity = 2, totalPrice = DebitAmount };
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(AssetsCreditedEvent), delivered);
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(AssetsCreditedEvent), delivered);
        await WaitForProcessedDeliveriesAsync(orderId, expected: 3);
        Assert.Equal(2m, await GetGoldAsync(client));

        // The stub catalog bids 100 KREDI per gram. A client that lost the first answer repeats its request.
        var key = Guid.NewGuid();
        var first = await SellGoldAsync(client, key, grams: 1);
        first.EnsureSuccessStatusCode();
        var retry = await SellGoldAsync(client, key, grams: 1);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());

        // Another sale under the same key is a mistake of the client, not a sale.
        await ProblemAssert.IsProblemWithLegacyMemberAsync(
            await SellGoldAsync(client, key, grams: 0.5m), HttpStatusCode.Conflict, "error");

        Assert.Equal(1m, await GetGoldAsync(client));
        Assert.Equal(WalletServiceContainers.WelcomeGrant - DebitAmount + 100, await GetBalanceAsync(client));
    }

    [Fact]
    public async Task Ledger_ListsEveryMovementNewestFirst_PagesByCursor_AndAddsUpToTheBalance()
    {
        var userId = Guid.NewGuid();
        using var client = _wallet.CreateClient(userId);

        // Reading the ledger of a user who has no wallet yet answers an empty page and opens none.
        var before = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/ledger");
        Assert.Equal(0, before.GetProperty("entries").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("nextCursor").ValueKind);
        Assert.Equal(0, await WalletRowsOfAsync(userId));

        Assert.Equal(WalletServiceContainers.WelcomeGrant, await GetBalanceAsync(client));

        // One order is paid, then cancelled: a charge and its refund. A second one is cancelled before
        // it was ever charged; its zero refund is a guard for the saga and must not show as a movement.
        var orderId = Guid.NewGuid();
        var neverCharged = Guid.NewGuid();
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRequestedEvent),
            new { orderId, customerId = userId, amount = DebitAmount, elementSymbol = "AU", quantity = 1 });
        await WaitForProcessedDeliveriesAsync(orderId, expected: 1);
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRefundRequestedEvent),
            new { orderId, customerId = userId, elementSymbol = "AU", quantity = 1 });
        await WaitForProcessedDeliveriesAsync(orderId, expected: 2);
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRefundRequestedEvent),
            new { orderId = neverCharged, customerId = userId, elementSymbol = "FE", quantity = 2 });
        await WaitForProcessedDeliveriesAsync(neverCharged, expected: 1);

        var first = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/ledger?limit=2");
        var newest = first.GetProperty("entries");
        Assert.Equal("KREDI", first.GetProperty("currency").GetString());
        Assert.Equal(2, newest.GetArrayLength());
        Assert.Equal("refund", newest[0].GetProperty("kind").GetString());
        Assert.Equal(DebitAmount, newest[0].GetProperty("deltaElx").GetDecimal());
        Assert.Equal("buy", newest[1].GetProperty("kind").GetString());
        Assert.Equal(-DebitAmount, newest[1].GetProperty("deltaElx").GetDecimal());
        Assert.Equal("AU", newest[1].GetProperty("symbol").GetString());
        Assert.Equal(1m, newest[1].GetProperty("grams").GetDecimal());
        Assert.Equal(orderId, newest[1].GetProperty("orderId").GetGuid());

        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        var second = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/me/ledger?limit=2&cursor={Uri.EscapeDataString(cursor!)}");
        var oldest = second.GetProperty("entries");
        Assert.Equal(1, oldest.GetArrayLength());
        Assert.Equal("grant", oldest[0].GetProperty("kind").GetString());
        Assert.Equal(WalletServiceContainers.WelcomeGrant, oldest[0].GetProperty("deltaElx").GetDecimal());
        Assert.Equal(JsonValueKind.Null, oldest[0].GetProperty("symbol").ValueKind);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);

        // The lines explain the balance: grant - charge + refund.
        var sum = newest.EnumerateArray().Concat(oldest.EnumerateArray())
            .Sum(line => line.GetProperty("deltaElx").GetDecimal());
        Assert.Equal(await GetBalanceAsync(client), sum);

        // Another user sees none of it, and a cursor the service did not issue is a 400 problem.
        using var stranger = _wallet.CreateClient(Guid.NewGuid());
        var foreign = await stranger.GetFromJsonAsync<JsonElement>("/api/v1/me/ledger");
        Assert.Equal(0, foreign.GetProperty("entries").GetArrayLength());
        await ProblemAssert.IsProblemWithLegacyMemberAsync(
            await client.GetAsync("/api/v1/me/ledger?cursor=yesterday"), HttpStatusCode.BadRequest, "error");
        await ProblemAssert.IsProblemWithLegacyMemberAsync(
            await client.GetAsync("/api/v1/me/ledger?limit=500"), HttpStatusCode.BadRequest, "error");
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

        // What the saga still sends for an order that was on its way must not open a wallet for the deleted account.
        var late = new { orderId = Guid.NewGuid(), customerId = userId, amount = DebitAmount, elementSymbol = "AU", quantity = 1 };
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRefundRequestedEvent), late);
        await SagaEventPublisher.PublishAsync(_wallet.Infrastructure, nameof(PaymentRequestedEvent), late);
        await WaitForProcessedDeliveriesAsync(late.orderId, expected: 2);
        Assert.Equal(0, await WalletRowsOfAsync(userId));
    }

    private static async Task<decimal> GetBalanceAsync(HttpClient client)
    {
        var wallet = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/wallet");
        return wallet.GetProperty("balanceElx").GetDecimal();
    }

    /// <summary>Grams of plain gold the caller holds; there is no other holding in these tests.</summary>
    private static async Task<decimal> GetGoldAsync(HttpClient client)
    {
        var holdings = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/holdings");
        return Assert.Single(holdings.EnumerateArray()).GetProperty("grams").GetDecimal();
    }

    private static Task<HttpResponseMessage> SellGoldAsync(HttpClient client, Guid key, decimal grams)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/desk/sell")
        {
            Content = JsonContent.Create(new { symbol = "Au", grams }),
        };
        request.Headers.Add("Idempotency-Key", key.ToString());
        return client.SendAsync(request);
    }

    /// <summary>Rows that name <paramref name="userId"/> in the wallet database: wallet, holdings, ledger and deliveries.</summary>
    private async Task<long> WalletRowsOfAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(
            IntegrationTestSettings.BuildPostgresConnection(_wallet.Infrastructure, WalletDatabase));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM wallets WHERE user_id = @id)
                 + (SELECT count(*) FROM holdings WHERE user_id = @id)
                 + (SELECT count(*) FROM ledger WHERE user_id = @id)
                 + (SELECT count(*) FROM asset_credits WHERE user_id = @id)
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

        Assert.Fail($"wallet-service handled {processed} of {expected} deliveries for the order in time.");
    }
}
