using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.DTOs;
using Element.Services.Identity.Core.Entities;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The account's limits and cut-offs when requests overlap, on real PostgreSQL. Each test either sends a burst
/// or holds the account row from a second connection, so the interleaving that used to slip through happens
/// every time: five wrong passwords, twenty sessions, one account per address, and nothing left open or
/// unmarked by a sign-in that overlaps a new password or a deletion.
/// </summary>
[Trait("Category", "Integration")]
public sealed class IdentityConcurrencyIntegrationTests(IntegrationTestContainers containers) : IClassFixture<IntegrationTestContainers>
{
    private const string LockAccount = "SELECT 1 FROM \"AspNetUsers\" WHERE \"Id\" = @id FOR UPDATE";

    [Fact]
    public async Task WrongPasswordsSentAtOnce_AreCountedOneByOne_SoTheFifthLocksTheAccount()
    {
        await using var app = new IdentityApp(containers, CountingHasher.Install);
        var (email, _) = await app.RegisterAsync();

        var guesses = await Task.WhenAll(Enumerable.Range(0, 12).Select(guess => app.SignInAsync(email, $"wrong-guess-{guess}")));

        // Four are answered "wrong", the fifth locks, and the answer to those after it no longer depends on the password.
        Assert.Equal(4, guesses.Count(answer => answer.StatusCode == HttpStatusCode.Unauthorized));
        Assert.Equal(8, guesses.Count(answer => answer.StatusCode == HttpStatusCode.TooManyRequests));
        CountingHasher.StartOver();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await app.SignInAsync(email)).StatusCode);
        // A locked account is no way to keep the server busy.
        Assert.Equal(0, CountingHasher.Comparisons);
    }

    /// <summary>
    /// Comparing a password takes far longer than everything else a sign-in does. A connection held meanwhile is
    /// one the next caller waits for, and the pool has 20 (docker-compose.yml).
    /// </summary>
    [Theory]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v1/auth/password/change")]
    [InlineData("/api/v1/auth/delete")]
    public async Task APassword_IsComparedBeforeTheAccountIsLocked_AndNotOnceMoreUnderTheLock(string path)
    {
        await using var app = new IdentityApp(containers, CountingHasher.Install);
        var (email, userId) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);
        await using var other = await app.OpenConnectionAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await IdentityApp.ExecuteAsync(other, LockAccount, ("id", userId));
        CountingHasher.StartOver();

        // One body for all three; each reads the fields it knows.
        var request = app.SendAsync(HttpMethod.Post, path, accessToken, new
        {
            email,
            password = path.EndsWith("change", StringComparison.Ordinal) ? "AnotherPassword2!" : IdentityApp.Password,
            currentPassword = IdentityApp.Password,
            confirmation = IdentityApp.DeleteConfirmation,
        });
        await app.UntilBlockedOrDoneAsync(request);
        var whileItWaited = CountingHasher.Comparisons;
        await transaction.CommitAsync();

        Assert.Equal(HttpStatusCode.OK, (await request).StatusCode);
        Assert.Equal(1, whileItWaited);
        Assert.Equal(1, CountingHasher.Comparisons);
    }

    [Fact]
    public async Task SignInsAtOnce_NeverLeaveMoreThanTwentySessionsOpen()
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();

        var signIns = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => app.SignInAsync(email)));

        Assert.All(signIns, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        Assert.Equal(20L, await app.ScalarAsync<long>("SELECT count(*) FROM \"UserSessions\" WHERE \"UserId\" = @p", userId));
    }

    [Fact]
    public async Task SignInWithTheOldPassword_WhileTheNewOneIsBeingSaved_DoesNotLeaveASessionOpen()
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();

        // What a password change writes, not committed yet: the new password, a new stamp, no sessions.
        await using var change = await app.OpenConnectionAsync();
        await using var transaction = await change.BeginTransactionAsync();
        await IdentityApp.ExecuteAsync(change,
            "UPDATE \"AspNetUsers\" SET \"PasswordHash\" = @hash, \"SecurityStamp\" = @stamp, \"ConcurrencyStamp\" = @stamp WHERE \"Id\" = @id",
            ("hash", new PasswordHasher<object>().HashPassword(new object(), "AnotherPassword2!")), ("stamp", Guid.NewGuid().ToString("N")), ("id", userId));
        await IdentityApp.ExecuteAsync(change, "DELETE FROM \"UserSessions\" WHERE \"UserId\" = @id", ("id", userId));

        var signIn = app.SignInAsync(email);
        await app.UntilBlockedOrDoneAsync(signIn);
        await transaction.CommitAsync();
        var answer = await signIn;

        // A session opened with the old password would be renewed for months although the password is gone.
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM \"UserSessions\" WHERE \"UserId\" = @p", userId));
        Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
    }

    [Fact]
    public async Task SameAddressRegisteredSeveralTimesAtOnce_BecomesOneAccount_AndTheRestAreToldItIsTaken()
    {
        await using var app = new IdentityApp(containers);
        var request = new RegisterRequest($"twice-{Guid.NewGuid():N}@test.local", IdentityApp.Password, "Test", "User");

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => app.Client.PostAsJsonAsync("/api/v1/auth/register", request)));

        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.OK);
        foreach (var refused in answers.Where(answer => answer.StatusCode != HttpStatusCode.OK))
        {
            var problem = await ProblemAssert.IsProblemAsync(refused, HttpStatusCode.BadRequest);
            Assert.Contains(problem.GetProperty("errors").EnumerateObject(), error => error.Name == "DuplicateEmail");
        }

        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM \"AspNetUsers\" WHERE \"Email\" = @p", request.Email));
    }

    [Fact]
    public async Task SessionOpenedWhileTheAccountIsBeingDeleted_IsMarkedForTheGatewayToo()
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);
        var lateSession = Guid.NewGuid();

        // A sign-in that got to the account first: it holds the row, and commits its session while the
        // deletion waits for the row.
        await using var signIn = await app.OpenConnectionAsync();
        await using var transaction = await signIn.BeginTransactionAsync();
        await IdentityApp.ExecuteAsync(signIn, LockAccount, ("id", userId));
        var deletion = app.SendAsync(HttpMethod.Post, "/api/v1/auth/delete", accessToken,
            new { password = IdentityApp.Password, confirmation = IdentityApp.DeleteConfirmation });
        await app.UntilBlockedOrDoneAsync(deletion);
        await IdentityApp.ExecuteAsync(signIn, """
            INSERT INTO "UserSessions" ("Id", "UserId", "TokenHash", "CreatedAt", "RotatedAt", "ExpiresAt", "LatestEndAt")
            VALUES (@session, @id, @hash, now(), now(), now() + interval '14 days', now() + interval '90 days')
            """, ("session", lateSession), ("id", userId), ("hash", Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()) + new string('0', 32)));
        await transaction.CommitAsync();
        (await deletion).EnsureSuccessStatusCode();

        // The gateway trusts an access token until it runs out unless the session is marked.
        Assert.Equal("ended", await app.SessionMarkAsync(IdentityApp.SessionIdOf(accessToken)));
        Assert.Equal("ended", await app.SessionMarkAsync(lateSession));
    }

    [Fact]
    public async Task RequestsThatWaitedForAnAccountThatIsNowDeleted_AreRefused_AndNotAnErrorOfTheServer()
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);

        await using var deletion = await app.OpenConnectionAsync();
        await using var transaction = await deletion.BeginTransactionAsync();
        await IdentityApp.ExecuteAsync(deletion, "DELETE FROM \"AspNetUsers\" WHERE \"Id\" = @id", ("id", userId));
        var webhook = app.SendAsync(HttpMethod.Post, "/api/v1/webhooks", accessToken,
            new { url = "https://example.test/hook", events = new[] { "price.updated" }, secret = "s" });
        await app.UntilBlockedOrDoneAsync(webhook);
        var learning = app.SendAsync(HttpMethod.Put, "/api/v1/auth/learning", accessToken,
            new { discoveries = new[] { "h2o" }, lessons = Array.Empty<string>() });
        var key = app.SendAsync(HttpMethod.Post, "/api/v1/api-keys/generate", accessToken, new GenerateKeyRequest("late"));
        await Task.Delay(TimeSpan.FromSeconds(1));
        await transaction.CommitAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await webhook).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await learning).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await key).StatusCode);
    }

    [Fact]
    public async Task KeyRequestedWithTheOldSession_WhileTheNewPasswordIsBeingSaved_IsNotIssued()
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);

        await using var change = await app.OpenConnectionAsync();
        await using var transaction = await change.BeginTransactionAsync();
        await IdentityApp.ExecuteAsync(change,
            "UPDATE \"AspNetUsers\" SET \"SecurityStamp\" = @stamp WHERE \"Id\" = @id", ("stamp", Guid.NewGuid().ToString("N")), ("id", userId));
        var request = app.SendAsync(HttpMethod.Post, "/api/v1/api-keys/generate", accessToken, new GenerateKeyRequest("late"));
        await app.UntilBlockedOrDoneAsync(request);
        await transaction.CommitAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await request).StatusCode);
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM \"ApiKeys\" WHERE \"UserId\" = @p", userId));
    }

    [Fact]
    public async Task WebhookRequestedWithTheOldSession_WhileTheNewPasswordIsBeingSaved_IsNotRegistered()
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);

        await using var change = await app.OpenConnectionAsync();
        await using var transaction = await change.BeginTransactionAsync();
        await IdentityApp.ExecuteAsync(change,
            "UPDATE \"AspNetUsers\" SET \"SecurityStamp\" = @stamp WHERE \"Id\" = @id", ("stamp", Guid.NewGuid().ToString("N")), ("id", userId));
        var request = app.SendAsync(HttpMethod.Post, "/api/v1/webhooks", accessToken,
            new { url = "https://example.test/hook", events = new[] { "order.updated" }, secret = "s" });
        await app.UntilBlockedOrDoneAsync(request);
        await transaction.CommitAsync();

        // It would outlive the new password and go on sending the account's orders to whoever held the old session.
        Assert.Equal(HttpStatusCode.Unauthorized, (await request).StatusCode);
        Assert.Equal(0L, await app.ScalarAsync<long>("SELECT count(*) FROM \"WebhookSubscriptions\" WHERE \"UserId\" = @p", userId));
    }

    [Fact]
    public async Task TwoPasswordChangesAtOnce_OnlyOneWins_AndItsPasswordIsTheOneThatWorks()
    {
        await using var app = new IdentityApp(containers);
        var (email, _) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);

        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(number => app.SendAsync(
            HttpMethod.Post, "/api/v1/auth/password/change", accessToken,
            new { currentPassword = IdentityApp.Password, password = $"AnotherPassword{number}!" })));

        var winner = Array.FindIndex(answers, answer => answer.IsSuccessStatusCode);
        Assert.Single(answers, answer => answer.IsSuccessStatusCode);
        Assert.Contains(answers[1 - winner].StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized });
        Assert.Equal(HttpStatusCode.OK, (await app.SignInAsync(email, $"AnotherPassword{winner}!")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.SignInAsync(email, $"AnotherPassword{1 - winner}!")).StatusCode);
    }

    [Fact]
    public async Task TwoDeletionsAtOnce_DeleteTheAccountOnce_AndAnnounceItOnce()
    {
        await using var app = new IdentityApp(containers);
        var (email, userId) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);
        var body = new { password = IdentityApp.Password, confirmation = IdentityApp.DeleteConfirmation };

        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => app.SendAsync(HttpMethod.Post, "/api/v1/auth/delete", accessToken, body)));

        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.OK);
        Assert.Single(answers, answer => answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Conflict);
        Assert.Equal(1L, await app.ScalarAsync<long>("SELECT count(*) FROM \"AccountErasures\" WHERE \"UserId\" = @p", userId));
    }

    [Fact]
    public async Task ProgressSentFromManyDevicesAtOnce_LosesNothing()
    {
        await using var app = new IdentityApp(containers);
        var (email, _) = await app.RegisterAsync();
        var (accessToken, _) = await app.TokensAsync(email);
        string[] slugs = ["h2o", "co2", "nh3", "nacl", "ch4", "h2o2"];

        // Every device knows one discovery of its own plus the shared first one.
        var answers = await Task.WhenAll(slugs.Select(slug => app.SendAsync(
            HttpMethod.Put, "/api/v1/auth/learning", accessToken, new { discoveries = new[] { slug, slugs[0] }.Distinct(), lessons = Array.Empty<string>() })));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        var stored = await (await app.SendAsync(HttpMethod.Get, "/api/v1/auth/learning", accessToken)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(slugs.Order(), stored.GetProperty("discoveries").EnumerateArray().Select(slug => slug.GetString()!).Order());
    }

    [Fact]
    public async Task ResetLinksAskedForAtOnce_SendOneMail()
    {
        var mailer = new CountingMailer();
        await using var app = new IdentityApp(containers, builder => builder.ConfigureTestServices(services => services.AddSingleton<IAccountMailer>(mailer)));
        var (email, _) = await app.RegisterAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => app.Client.PostAsJsonAsync("/api/v1/auth/password/forgot", new { email })));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode));
        Assert.Equal(1, mailer.Sent);
    }

    [Fact]
    public async Task AFollowUpAnotherReplicaIsAnnouncing_IsLeftToThatReplica()
    {
        // The app's own job stays out of the way; the test runs the use case itself.
        await using var app = new IdentityApp(containers, builder => builder.UseSetting("AccountErasure:CheckEvery", "1.00:00:00"));
        var (theirs, ours, tooEarly) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var connection = await app.OpenConnectionAsync();
        await IdentityApp.ExecuteAsync(connection, """
            INSERT INTO "AccountErasures" ("UserId", "DeletedAt")
            VALUES (@theirs, now() - interval '2 hours'), (@ours, now() - interval '1 hour'), (@tooEarly, now() - interval '20 minutes')
            """, ("theirs", theirs), ("ours", ours), ("tooEarly", tooEarly));

        await using var replica = await connection.BeginTransactionAsync();
        await IdentityApp.ExecuteAsync(connection, "SELECT 1 FROM \"AccountErasures\" WHERE \"UserId\" = @id FOR UPDATE", ("id", theirs));
        await using var scope = app.Services.CreateAsyncScope();
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var announced = await scope.ServiceProvider.GetRequiredService<AccountErasureService>()
            .SendDueFollowUpsAsync(TimeSpan.FromMinutes(30), patience.Token);

        Assert.Equal(1, announced);
        const string isSent = "SELECT \"FollowUpSentAt\" IS NOT NULL FROM \"AccountErasures\" WHERE \"UserId\" = @p";
        Assert.True(await app.ScalarAsync<bool>(isSent, ours));
        Assert.False(await app.ScalarAsync<bool>(isSent, theirs));
        Assert.False(await app.ScalarAsync<bool>(isSent, tooEarly));
    }

    [Fact]
    public async Task LockingAnAccount_ShowsItAsItIsNow_EvenWhenTheSameRequestReadItBefore()
    {
        await using var app = new IdentityApp(containers);
        var (_, userId) = await app.RegisterAsync();
        await using var request = app.Services.CreateAsyncScope();

        // Making a token reads the account through EF, which keeps that copy for the rest of the request.
        await request.ServiceProvider.GetRequiredService<IEmailConfirmation>().NewTokenAsync(userId);
        await using var connection = await app.OpenConnectionAsync();
        await IdentityApp.ExecuteAsync(connection, "UPDATE \"AspNetUsers\" SET \"SecurityStamp\" = 'changed-meanwhile' WHERE \"Id\" = @id", ("id", userId));

        await using var transaction = await request.ServiceProvider.GetRequiredService<ITransactions>().BeginAsync();
        var locked = await request.ServiceProvider.GetRequiredService<IAccounts>().LockAsync(userId);

        Assert.Equal("changed-meanwhile", locked!.SecurityStamp);
    }

    /// <summary>
    /// Everything that locks or ends something of one account, at the same time. Whatever each request is told,
    /// none may run into a deadlock or a lost row and answer with an error of the server.
    /// </summary>
    [Fact]
    public async Task EverythingAtOnceForOneAccount_NeverFailsTheServer()
    {
        await using var app = new IdentityApp(containers);
        var (email, _) = await app.RegisterAsync();
        var sessions = new List<(string AccessToken, string RefreshToken)>();
        for (var signIn = 0; signIn < 6; signIn++)
        {
            sessions.Add(await app.TokensAsync(email));
        }

        var requests = new List<Task<HttpResponseMessage>>();
        for (var round = 0; round < 4; round++)
        {
            foreach (var (accessToken, refreshToken) in sessions)
            {
                requests.Add(app.RefreshAsync(refreshToken));
                requests.Add(app.SendAsync(HttpMethod.Post, "/api/v1/api-keys/generate", accessToken, new GenerateKeyRequest("storm")));
                requests.Add(app.SendAsync(HttpMethod.Put, "/api/v1/auth/learning", accessToken, new { discoveries = new[] { "h2o" }, lessons = Array.Empty<string>() }));
            }

            requests.Add(app.SignInAsync(email));
            requests.Add(app.SendAsync(HttpMethod.Post, "/api/v1/auth/session/logout", sessions[round].AccessToken));
            requests.Add(app.SendAsync(HttpMethod.Post, "/api/v1/auth/password/change", sessions[5].AccessToken,
                new { currentPassword = IdentityApp.Password, password = IdentityApp.Password }));
        }

        var answers = await Task.WhenAll(requests);

        Assert.DoesNotContain(answers, answer => (int)answer.StatusCode >= 500);
    }

    private sealed class CountingMailer : IAccountMailer
    {
        private int _sent;

        public bool Enabled => true;

        public int Sent => _sent;

        public Task<bool> SendAsync(AccountMail mail, CancellationToken ct)
        {
            Interlocked.Increment(ref _sent);
            return Task.FromResult(true);
        }

        public void SendInBackground(AccountMail mail) => Interlocked.Increment(ref _sent);
    }
}
