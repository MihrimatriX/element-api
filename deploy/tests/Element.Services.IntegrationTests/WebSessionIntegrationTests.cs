using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Element.Gateway.Middleware;
using Element.Services.Identity.API.Controllers;
using Element.Services.Identity.Core.DTOs;
using Element.Services.Identity.Core.Entities;
using Element.Services.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Yarp.ReverseProxy.Forwarder;

namespace Element.Services.IntegrationTests;

/// <summary>
/// The web session (ADR 0009) on real Postgres and Redis. First identity-service on its own: signing in sets
/// two httpOnly cookies, the refresh token is replaced on every renewal, a replaced token that comes back
/// ends the session, and signing out, a new password and deleting the account end it too. Then the real
/// gateway in front of that identity-service: the access cookie opens protected routes without an API key,
/// an ended session is refused on its next request, and a request another site makes the browser send is
/// refused before it reaches a backend.
/// </summary>
[Trait("Category", "Integration")]
public class WebSessionIntegrationTests : IClassFixture<IntegrationTestContainers>
{
    private const string Password = "Password1!";
    private const string JwtSecret = "IntegrationTestSecretKey_Minimum32Chars!";
    private const string InternalKey = "test-internal-key";
    private const string AccessCookie = "element_session";
    private const string RefreshCookie = "element_refresh";
    private const string RefreshPath = "/api/v1/auth/session/refresh";
    private const string LogoutPath = "/api/v1/auth/session/logout";
    private const string ProfilePath = "/api/v1/auth/profile";
    /// <summary>The page the web app is served from in these tests; the gateway allows it by default.</summary>
    private const string WebOrigin = "http://localhost:5173";
    /// <summary>Nothing listens here: a request that gets past the gateway's checks ends as a 502.</summary>
    private const string UnreachableCatalogUrl = "http://127.0.0.1:59999";
    /// <summary>A route that needs a caller. The catalogue behind it is not running.</summary>
    private const string ProtectedPath = "/api/v1/elements/Au/history";

    private readonly IntegrationTestContainers _containers;

    public WebSessionIntegrationTests(IntegrationTestContainers containers)
    {
        _containers = containers;
    }

    // ---------------------------------------------------------------------------------------------
    // identity-service on its own
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SignIn_SetsTwoHttpOnlyStrictCookies_AndTheRefreshCookieOnlyTravelsToTheSessionEndpoints()
    {
        await using var identity = CreateIdentityFactory();
        var browser = new Browser(identity);
        var email = await RegisterAsync(identity);

        var login = await browser.PostAsync("/api/v1/auth/login", new LoginRequest(email, Password));

        login.EnsureSuccessStatusCode();
        Assert.True(login.Headers.CacheControl?.NoStore);
        var access = Assert.Single(SetCookies(login), cookie => cookie.StartsWith(AccessCookie + "="));
        var refresh = Assert.Single(SetCookies(login), cookie => cookie.StartsWith(RefreshCookie + "="));
        foreach (var cookie in new[] { access, refresh })
        {
            Assert.Contains("; httponly", cookie);
            Assert.Contains("; samesite=strict", cookie);
            // This test stack is served over http; see the next test for https.
            Assert.DoesNotContain("secure", cookie);
        }

        Assert.Contains("; path=/api/v1;", access);
        Assert.Contains("; max-age=900;", access);
        Assert.Contains("; path=/api/v1/auth/session;", refresh);
        Assert.StartsWith(RefreshCookie + "=ele_rt_", refresh);

        var body = await login.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotEqual(Guid.Empty, body!.UserId);
        Assert.Equal(900, body.ExpiresInSeconds);
        Assert.InRange(body.SessionExpiresAt, DateTime.UtcNow.AddDays(13.9), DateTime.UtcNow.AddDays(14.1));
        // A script reads the same token from the body; the web app never does.
        Assert.Equal(browser.Cookie(AccessCookie), body.Token);

        // The cookie alone is not a credential for identity-service: the gateway turns it into a Bearer header.
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(ProfilePath)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ProfilePath, bearer: body.Token)).StatusCode);

        // Only the hash of the refresh token is stored.
        var stored = await ScalarAsync<string>("SELECT \"TokenHash\" FROM \"UserSessions\" WHERE \"UserId\" = @id", body.UserId);
        Assert.Equal(SecretHash.Of(browser.Cookie(RefreshCookie)!).Value, stored);
    }

    [Fact]
    public async Task SignIn_MarksTheCookiesSecure_WhenTheWebAppIsServedOverHttps()
    {
        await using var identity = CreateIdentityFactory(webOrigin: "https://elements.example");
        var browser = new Browser(identity);

        var login = await browser.PostAsync("/api/v1/auth/login", new LoginRequest(await RegisterAsync(identity), Password));

        Assert.All(SetCookies(login), cookie => Assert.Contains("; secure;", cookie));
    }

    [Fact]
    public async Task Refresh_ReplacesBothTokens_AndTheReplacedOneGetsTheSameNewOneForAMoment()
    {
        var clock = new HandMovedClock();
        await using var identity = CreateIdentityFactory(clock);
        var browser = await SignInAsync(identity);
        var firstAccess = browser.Cookie(AccessCookie);
        var firstRefresh = browser.Cookie(RefreshCookie);
        var otherTab = browser.Copy();

        var renewed = await browser.PostAsync(RefreshPath);

        renewed.EnsureSuccessStatusCode();
        var session = await renewed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(900, session.GetProperty("expiresInSeconds").GetInt32());
        // The new access token is in its cookie only.
        Assert.False(session.TryGetProperty("token", out _));
        Assert.NotEqual(firstRefresh, browser.Cookie(RefreshCookie));
        Assert.NotEqual(firstAccess, browser.Cookie(AccessCookie));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ProfilePath, bearer: browser.Cookie(AccessCookie))).StatusCode);

        // Another tab that woke up at the same moment still holds the token that was just replaced. It gets
        // a new access token and the very refresh token the first tab received: tabs share one cookie jar, and
        // whichever answer comes last must leave the session's current token in it.
        var rerun = await otherTab.PostAsync(RefreshPath);
        rerun.EnsureSuccessStatusCode();
        Assert.Contains(SetCookies(rerun), cookie => cookie.StartsWith(AccessCookie + "="));
        Assert.Equal(browser.Cookie(RefreshCookie), otherTab.Cookie(RefreshCookie));
        Assert.Equal(HttpStatusCode.OK, (await otherTab.GetAsync(ProfilePath, bearer: otherTab.Cookie(AccessCookie))).StatusCode);

        // The browser's own next renewal works as usual.
        clock.Advance(TimeSpan.FromMinutes(15));
        (await browser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task RenewalWhoseAnswerIsLost_IsAskedForAgain_AndTheBrowserStaysSignedIn()
    {
        var clock = new HandMovedClock();
        await using var identity = CreateIdentityFactory(clock);
        var browser = await SignInAsync(identity);
        for (var quarterOfAnHour = 0; quarterOfAnHour < 3; quarterOfAnHour++)
        {
            clock.Advance(TimeSpan.FromMinutes(15));
            // The server renews, but its answer never arrives: the browser keeps the cookies it had.
            (await browser.Copy().PostAsync(RefreshPath)).EnsureSuccessStatusCode();
            clock.Advance(TimeSpan.FromSeconds(9));

            (await browser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        }

        // Every renewal so far had to be asked for twice. The next one finds the session's current token.
        clock.Advance(TimeSpan.FromMinutes(15));
        (await browser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ProfilePath, bearer: browser.Cookie(AccessCookie))).StatusCode);
    }

    [Fact]
    public async Task CopiedToken_PresentedWithinTheMoment_IsStillNoticedAtTheNextRenewal()
    {
        var clock = new HandMovedClock();
        await using var identity = CreateIdentityFactory(clock);
        var browser = await SignInAsync(identity);
        var thief = browser.Copy();
        (await browser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        // Within the ten seconds nobody can tell the copy from a second tab.
        (await thief.PostAsync(RefreshPath)).EnsureSuccessStatusCode();

        clock.Advance(TimeSpan.FromMinutes(15));
        (await browser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromMinutes(15));

        // Two holders of one token cannot both be the one that renews it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.PostAsync(RefreshPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync(RefreshPath)).StatusCode);
    }

    [Fact]
    public async Task RenewalByAnOlderVersionOfTheService_IsRepeatedAsThatVersionDid_AndEndsNothing()
    {
        await using var identity = CreateIdentityFactory();
        var browser = await SignInAsync(identity);
        // During a rollout an old replica replaces the token with one that only it could name: the row looks
        // like after any renewal, but the new token cannot be made again here.
        await using (var connection = new Npgsql.NpgsqlConnection(IdentityConnectionString))
        await using (var command = new Npgsql.NpgsqlCommand("""
            UPDATE "UserSessions" SET "PreviousTokenHash" = "TokenHash", "TokenHash" = @unknown, "RotatedAt" = now() WHERE "TokenHash" = @current
            """, connection))
        {
            await connection.OpenAsync();
            command.Parameters.AddWithValue("unknown", RefreshToken.NewFamily().Hash.Value);
            command.Parameters.AddWithValue("current", SecretHash.Of(browser.Cookie(RefreshCookie)!).Value);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var repeated = await browser.PostAsync(RefreshPath);

        repeated.EnsureSuccessStatusCode();
        Assert.Contains(SetCookies(repeated), cookie => cookie.StartsWith(AccessCookie + "="));
        // Better no cookie than one that is not the session's.
        Assert.DoesNotContain(SetCookies(repeated), cookie => cookie.StartsWith(RefreshCookie + "="));
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ProfilePath, bearer: browser.Cookie(AccessCookie))).StatusCode);
    }

    [Fact]
    public async Task ReplacedRefreshToken_ThatComesBackLater_EndsTheSessionForEveryone()
    {
        var clock = new HandMovedClock();
        await using var identity = CreateIdentityFactory(clock);
        var browser = await SignInAsync(identity);
        // Someone copied the refresh token out of the browser before it was renewed.
        var thief = browser.Copy();
        (await browser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        var accessToken = browser.Cookie(AccessCookie);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(ProfilePath, bearer: accessToken)).StatusCode);

        clock.Advance(UserSession.ReplacedTokenGrace + TimeSpan.FromSeconds(1));
        var stolen = await thief.PostAsync(RefreshPath);

        await ProblemAssert.IsProblemAsync(stolen, HttpStatusCode.Unauthorized);
        // The answer also tells the browser to drop what it holds.
        Assert.Null(thief.Cookie(RefreshCookie));
        Assert.Null(thief.Cookie(AccessCookie));
        // Neither side can tell which of the two is the owner, so both are out: the real browser's current
        // refresh token is refused and its access token stops working although it has minutes left.
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync(RefreshPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(ProfilePath, bearer: accessToken)).StatusCode);
    }

    [Fact]
    public async Task ReplacedRefreshToken_IsRecognised_HoweverOftenTheThiefRenewedInTheMeantime()
    {
        await using var identity = CreateIdentityFactory();
        var browser = await SignInAsync(identity);
        // Someone copied the refresh token and renews at once, several times: the token the browser still
        // holds is not the one before the current one any more.
        var thief = browser.Copy();
        for (var renewal = 0; renewal < 3; renewal++)
        {
            (await thief.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        }

        // The browser wakes up with the token it was given at sign-in.
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync(RefreshPath)).StatusCode);

        // That gives the thief away: the session is over for both, not only for the owner.
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.PostAsync(RefreshPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await thief.GetAsync(ProfilePath, bearer: thief.Cookie(AccessCookie))).StatusCode);
    }

    [Fact]
    public async Task RenewalsAtOnce_WithTheSameToken_AllSucceed_AndAllGetTheSameNewToken()
    {
        var clock = new HandMovedClock();
        await using var identity = CreateIdentityFactory(clock);
        var browser = await SignInAsync(identity);
        var tabs = Enumerable.Range(0, 4).Select(_ => browser.Copy()).ToArray();

        var answers = await Task.WhenAll(tabs.Select(tab => tab.PostAsync(RefreshPath)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        // The browser keeps the cookie of whichever answer arrives last, so it must not matter which one that is.
        var current = Assert.Single(tabs.Select(tab => tab.Cookie(RefreshCookie)).Distinct());
        Assert.NotEqual(browser.Cookie(RefreshCookie), current);
        clock.Advance(TimeSpan.FromMinutes(15));
        (await tabs[^1].PostAsync(RefreshPath)).EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ele_rt_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("not-a-refresh-token")]
    public async Task Refresh_WithoutAKnownToken_Is401_AndRemovesTheCookies(string? refreshToken)
    {
        await using var identity = CreateIdentityFactory();
        var browser = new Browser(identity);
        if (refreshToken is not null)
        {
            browser.Set(RefreshCookie, refreshToken, "/api/v1/auth/session");
        }

        var answer = await browser.PostAsync(RefreshPath);

        var problem = await ProblemAssert.IsProblemAsync(answer, HttpStatusCode.Unauthorized);
        Assert.Equal("Session expired. Sign in again.", problem.GetProperty("detail").GetString());
        Assert.Contains(SetCookies(answer), cookie => cookie.StartsWith(AccessCookie + "=;") && cookie.Contains("expires=Thu, 01 Jan 1970"));
        Assert.Contains(SetCookies(answer), cookie => cookie.StartsWith(RefreshCookie + "=;") && cookie.Contains("path=/api/v1/auth/session"));
    }

    [Fact]
    public async Task Session_EndsAfterFourteenDaysWithoutARenewal_AndNinetyDaysAfterTheSignInAtTheLatest()
    {
        var clock = new HandMovedClock();
        await using var identity = CreateIdentityFactory(clock);
        var idle = await SignInAsync(identity);
        var busy = await SignInAsync(identity);

        clock.Advance(TimeSpan.FromDays(13));
        (await busy.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromDays(2));

        // Fifteen days without a renewal: over. The other one was renewed two days ago.
        Assert.Equal(HttpStatusCode.Unauthorized, (await idle.PostAsync(RefreshPath)).StatusCode);
        (await busy.PostAsync(RefreshPath)).EnsureSuccessStatusCode();

        // Renewed every ten days it reaches day 85; the renewal there may not carry it past day 90.
        for (var day = 25; day <= 85; day += 10)
        {
            clock.Advance(TimeSpan.FromDays(10));
            (await busy.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        }

        clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(HttpStatusCode.Unauthorized, (await busy.PostAsync(RefreshPath)).StatusCode);
    }

    [Fact]
    public async Task SignOut_EndsTheSession_AndIsHarmlessToRepeat()
    {
        await using var identity = CreateIdentityFactory();
        var browser = await SignInAsync(identity);
        var otherBrowser = await SignInAsync(identity, browser.Email);
        var accessToken = browser.Cookie(AccessCookie);
        var refreshToken = browser.Cookie(RefreshCookie);

        var signOut = await browser.PostAsync(LogoutPath);

        Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);
        Assert.Null(browser.Cookie(AccessCookie));
        Assert.Null(browser.Cookie(RefreshCookie));
        // What the browser held is worthless now, also to someone who copied it earlier.
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync(ProfilePath, bearer: accessToken)).StatusCode);
        browser.Set(RefreshCookie, refreshToken!, "/api/v1/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync(RefreshPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync(LogoutPath)).StatusCode);

        // The same account signed in on another browser is not touched.
        (await otherBrowser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task SignOut_WithABearerTokenOnly_EndsThatTokensSession()
    {
        await using var identity = CreateIdentityFactory();
        var script = await SignInAsync(identity);
        var accessToken = script.Cookie(AccessCookie)!;
        var refreshToken = script.Cookie(RefreshCookie)!;
        var withoutCookies = new Browser(identity);

        var signOut = await withoutCookies.PostAsync(LogoutPath, bearer: accessToken);

        Assert.Equal(HttpStatusCode.NoContent, signOut.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await withoutCookies.GetAsync(ProfilePath, bearer: accessToken)).StatusCode);
        withoutCookies.Set(RefreshCookie, refreshToken, "/api/v1/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, (await withoutCookies.PostAsync(RefreshPath)).StatusCode);
    }

    [Fact]
    public async Task NewPassword_EndsEverySessionOfTheAccount_AndNobodyElses()
    {
        await using var identity = CreateIdentityFactory();
        var browser = await SignInAsync(identity);
        var phone = await SignInAsync(identity, browser.Email);
        var bystander = await SignInAsync(identity);

        var change = await browser.PostAsync(
            "/api/v1/auth/password/change",
            new { currentPassword = Password, password = "AnotherPassword2!" },
            bearer: browser.Cookie(AccessCookie));

        change.EnsureSuccessStatusCode();
        // The browser that changed the password is told to drop its cookies and signs in again like the rest.
        Assert.Null(browser.Cookie(AccessCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.PostAsync(RefreshPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync(ProfilePath, bearer: phone.Cookie(AccessCookie))).StatusCode);
        (await bystander.PostAsync(RefreshPath)).EnsureSuccessStatusCode();

        var again = new Browser(identity);
        (await again.PostAsync("/api/v1/auth/login", new LoginRequest(browser.Email, "AnotherPassword2!"))).EnsureSuccessStatusCode();
        (await again.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task TwentyFirstSignIn_EndsTheSessionThatWasUsedLongestAgo()
    {
        var clock = new HandMovedClock();
        await using var identity = CreateIdentityFactory(clock);
        var oldest = await SignInAsync(identity);
        clock.Advance(TimeSpan.FromMinutes(1));
        var second = await SignInAsync(identity, oldest.Email);
        for (var signIn = 3; signIn <= UserSession.MaxOpenPerAccount; signIn++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await SignInAsync(identity, oldest.Email);
        }

        // Twenty are open and all of them work.
        clock.Advance(TimeSpan.FromMinutes(1));
        (await oldest.PostAsync(RefreshPath)).EnsureSuccessStatusCode();

        // One more: the one that has been quiet longest goes, which is now the second, not the first.
        clock.Advance(TimeSpan.FromMinutes(1));
        var newest = await SignInAsync(identity, oldest.Email);

        Assert.Equal(HttpStatusCode.Unauthorized, (await second.PostAsync(RefreshPath)).StatusCode);
        (await oldest.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        (await newest.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
    }

    // ---------------------------------------------------------------------------------------------
    // the gateway in front of identity-service
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task ThroughTheGateway_TheAccessCookieOpensProtectedAndAccountRoutes_WithoutAnApiKey()
    {
        await using var identity = CreateIdentityFactory();
        await using var gateway = CreateGatewayFactory(identity);
        var browser = await SignInThroughGatewayAsync(identity, gateway);

        // Protected route: the gateway checks the token itself and lets the request through to the
        // catalogue, which is not running (502). Without the cookie it is the usual 401.
        Assert.Equal(HttpStatusCode.BadGateway, (await browser.GetAsync(ProtectedPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new Browser(gateway, WebOrigin).GetAsync(ProtectedPath)).StatusCode);

        // Account route: the gateway hands the cookie to identity-service as a Bearer header.
        var profile = await browser.GetAsync(ProfilePath);
        profile.EnsureSuccessStatusCode();
        Assert.Equal(browser.Email, (await profile.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());

        // A change made by the web app goes through with the cookie as well.
        var key = await browser.PostAsync("/api/v1/api-keys/generate", new GenerateKeyRequest("from the web app", 5));
        key.EnsureSuccessStatusCode();

        // Renewing through the gateway replaces the cookies, and the new access cookie works.
        var before = browser.Cookie(AccessCookie);
        (await browser.PostAsync(RefreshPath)).EnsureSuccessStatusCode();
        Assert.NotEqual(before, browser.Cookie(AccessCookie));
        Assert.Equal(HttpStatusCode.BadGateway, (await browser.GetAsync(ProtectedPath)).StatusCode);
    }

    [Fact]
    public async Task ThroughTheGateway_SigningOut_ClosesProtectedRoutesOnTheNextRequest()
    {
        await using var identity = CreateIdentityFactory();
        await using var gateway = CreateGatewayFactory(identity);
        var browser = await SignInThroughGatewayAsync(identity, gateway);
        var copied = browser.Copy();
        Assert.Equal(HttpStatusCode.BadGateway, (await copied.GetAsync(ProtectedPath)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync(LogoutPath)).StatusCode);

        // The copied access token is signed and has minutes left; the mark in Redis is what refuses it.
        var refused = await copied.GetAsync(ProtectedPath);
        var problem = await ProblemAssert.IsProblemAsync(refused, HttpStatusCode.Unauthorized);
        Assert.Equal("Session expired. Sign in again.", problem.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await copied.GetAsync(ProfilePath)).StatusCode);
    }

    [Fact]
    public async Task ThroughTheGateway_ANewPasswordAndADeletedAccount_CloseProtectedRoutesAtOnce()
    {
        await using var identity = CreateIdentityFactory();
        await using var gateway = CreateGatewayFactory(identity);
        var changing = await SignInThroughGatewayAsync(identity, gateway);
        var changingCopy = changing.Copy();
        var leaving = await SignInThroughGatewayAsync(identity, gateway);
        var leavingCopy = leaving.Copy();
        var bystander = await SignInThroughGatewayAsync(identity, gateway);

        (await changing.PostAsync("/api/v1/auth/password/change", new { currentPassword = Password, password = "AnotherPassword2!" }))
            .EnsureSuccessStatusCode();
        (await leaving.PostAsync("/api/v1/auth/delete", new { password = Password, confirmation = "HESABIMI SİL" }))
            .EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Unauthorized, (await changingCopy.GetAsync(ProtectedPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await leavingCopy.GetAsync(ProtectedPath)).StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, (await bystander.GetAsync(ProtectedPath)).StatusCode);
    }

    [Fact]
    public async Task ThroughTheGateway_AChangeAnotherSiteMakesTheBrowserSend_IsRefused_AndChangesNothing()
    {
        await using var identity = CreateIdentityFactory();
        await using var gateway = CreateGatewayFactory(identity);
        var browser = await SignInThroughGatewayAsync(identity, gateway);

        // The cookies are the victim's own; only the page that sends the request is someone else's.
        var forgedSignOut = await browser.PostFromAsync("https://evil.example", LogoutPath);
        var forgedKey = await browser.PostFromAsync(
            "https://evil.example", "/api/v1/api-keys/generate", new GenerateKeyRequest("planted", 10));
        // No browser sends a change without saying where it comes from; with the cookie that is refused too.
        var unnamed = await browser.PostFromAsync(origin: null, LogoutPath);

        foreach (var refused in new[] { forgedSignOut, forgedKey, unnamed })
        {
            var problem = await ProblemAssert.IsProblemAsync(refused, HttpStatusCode.Forbidden);
            Assert.Equal("Cross-Origin Request Refused", problem.GetProperty("title").GetString());
        }

        // Nothing happened: the session is open and no key was created.
        Assert.Equal(HttpStatusCode.BadGateway, (await browser.GetAsync(ProtectedPath)).StatusCode);
        var keys = await (await browser.GetAsync("/api/v1/api-keys")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(keys.EnumerateArray());

        // Signing a victim in to the attacker's account is the same kind of request and carries no cookie yet.
        var forgedSignIn = await new Browser(gateway, "https://evil.example")
            .PostAsync("/api/v1/auth/login", new LoginRequest(browser.Email, Password));
        Assert.Equal(HttpStatusCode.Forbidden, forgedSignIn.StatusCode);
        Assert.Empty(SetCookies(forgedSignIn));
    }

    [Fact]
    public async Task ThroughTheGateway_AScriptSignsInWithoutABrowser_AndUsesTheTokenFromTheBody()
    {
        await using var identity = CreateIdentityFactory();
        await using var gateway = CreateGatewayFactory(identity);
        var email = await RegisterAsync(identity);
        // curl: no Origin, no cookie jar.
        var script = gateway.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var login = await script.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<AuthResponse>())!.Token;

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/api-keys/generate")
        {
            Content = JsonContent.Create(new GenerateKeyRequest("script", 5)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var key = await script.SendAsync(request);
        key.EnsureSuccessStatusCode();

        // The API key, not the Bearer token, is what a script shows on protected routes.
        var rawKey = (await key.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("apiKey").GetString();
        var withBearer = new HttpRequestMessage(HttpMethod.Get, ProtectedPath);
        withBearer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await script.SendAsync(withBearer)).StatusCode);
        var withKey = new HttpRequestMessage(HttpMethod.Get, ProtectedPath);
        withKey.Headers.Add("X-API-Key", rawKey);
        Assert.Equal(HttpStatusCode.BadGateway, (await script.SendAsync(withKey)).StatusCode);
    }

    // ---------------------------------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------------------------------

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];

    private static async Task<string> RegisterAsync(WebApplicationFactory<AuthController> identity)
    {
        var email = $"session-{Guid.NewGuid():N}@test.local";
        (await identity.CreateClient().PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, Password, "Web", "Session")))
            .EnsureSuccessStatusCode();
        return email;
    }

    /// <summary>A browser signed in directly at identity-service, to a new account unless <paramref name="email"/> names one.</summary>
    private static async Task<Browser> SignInAsync(WebApplicationFactory<AuthController> identity, string? email = null)
    {
        var browser = new Browser(identity) { Email = email ?? await RegisterAsync(identity) };
        (await browser.PostAsync("/api/v1/auth/login", new LoginRequest(browser.Email, Password))).EnsureSuccessStatusCode();
        return browser;
    }

    /// <summary>A browser on the web app's page, signed in to a new account through the gateway.</summary>
    private static async Task<Browser> SignInThroughGatewayAsync(
        WebApplicationFactory<AuthController> identity, WebApplicationFactory<ApiKeyValidationMiddleware> gateway)
    {
        var browser = new Browser(gateway, WebOrigin) { Email = await RegisterAsync(identity) };
        (await browser.PostAsync("/api/v1/auth/login", new LoginRequest(browser.Email, Password))).EnsureSuccessStatusCode();
        return browser;
    }

    private WebApplicationFactory<AuthController> CreateIdentityFactory(TimeProvider? clock = null, string? webOrigin = null) =>
        new WebApplicationFactory<AuthController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", IdentityConnectionString);
            // The same Redis as the gateway: identity-service marks ended sessions there.
            builder.UseSetting("RedisConnection", _containers.RedisConnection);
            builder.UseSetting("JwtSettings:Secret", JwtSecret);
            builder.UseSetting("INTERNAL_API_KEY", InternalKey);
            if (webOrigin is not null)
            {
                builder.UseSetting("PUBLIC_WEB_ORIGIN", webOrigin);
            }

            IntegrationTestSettings.RabbitMqSettings(_containers)(builder);
            if (clock is not null)
            {
                builder.ConfigureTestServices(services => services.AddSingleton(clock));
            }
        });

    /// <summary>The real gateway on the Redis container; its identity-service is the one of the test, in process.</summary>
    private WebApplicationFactory<ApiKeyValidationMiddleware> CreateGatewayFactory(WebApplicationFactory<AuthController> identity) =>
        new WebApplicationFactory<ApiKeyValidationMiddleware>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RedisConnection", _containers.RedisConnection);
            builder.UseSetting("INTERNAL_API_KEY", InternalKey);
            builder.UseSetting("JwtSettings:Secret", JwtSecret);
            builder.UseSetting("ReverseProxy:Clusters:element-cluster:Destinations:destination1:Address", UnreachableCatalogUrl);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IForwarderHttpClientFactory>(new InProcessIdentity(identity));
                services.AddSingleton<IHttpClientFactory>(new InProcessIdentity(identity));
            });
        });

    private string IdentityConnectionString => IntegrationTestSettings.BuildPostgresConnection(_containers, "element_identity_db");

    private async Task<T> ScalarAsync<T>(string sql, Guid id)
    {
        await using var connection = new Npgsql.NpgsqlConnection(IdentityConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Sends what the gateway forwards to its identity cluster, and its API key questions, to the
    /// identity-service of the test, which has no port. Every other cluster goes over the network as usual.
    /// </summary>
    private sealed class InProcessIdentity(WebApplicationFactory<AuthController> identity) : IForwarderHttpClientFactory, IHttpClientFactory
    {
        private readonly ForwarderHttpClientFactory _network = new();

        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) =>
            context.ClusterId == "identity-cluster"
                ? new HttpMessageInvoker(identity.Server.CreateHandler())
                : _network.CreateClient(context);

        public HttpClient CreateClient(string name) => new(identity.Server.CreateHandler());
    }

    /// <summary>
    /// Starts at the current time and stands still until a test moves it: on a slow machine a repeat would
    /// otherwise come too late and count as theft.
    /// </summary>
    private sealed class HandMovedClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>
    /// As much of a browser as these tests need: it keeps the cookies an answer sets, sends each one only to
    /// the paths it is scoped to, and names the page it is on in the Origin header of every request that
    /// changes something. No test server client does that with cookies it cannot inspect.
    /// </summary>
    private sealed class Browser
    {
        private readonly HttpClient _client;
        private readonly string? _origin;
        private readonly Dictionary<string, (string Value, string Path)> _cookies = [];

        public Browser(WebApplicationFactory<AuthController> identity)
            : this(identity.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }), origin: null)
        {
        }

        public Browser(WebApplicationFactory<ApiKeyValidationMiddleware> gateway, string origin)
            : this(gateway.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }), origin)
        {
        }

        private Browser(HttpClient client, string? origin)
        {
            _client = client;
            _origin = origin;
        }

        /// <summary>The account this browser signed in to.</summary>
        public string Email { get; init; } = string.Empty;

        public string? Cookie(string name) => _cookies.TryGetValue(name, out var cookie) ? cookie.Value : null;

        public void Set(string name, string value, string path) => _cookies[name] = (value, path);

        /// <summary>A second holder of the same cookies: another tab, or someone who copied them.</summary>
        public Browser Copy()
        {
            var copy = new Browser(_client, _origin) { Email = Email };
            foreach (var (name, cookie) in _cookies)
            {
                copy._cookies[name] = cookie;
            }

            return copy;
        }

        public Task<HttpResponseMessage> GetAsync(string path, string? bearer = null) =>
            SendAsync(HttpMethod.Get, path, body: null, bearer, _origin);

        public Task<HttpResponseMessage> PostAsync(string path, object? body = null, string? bearer = null) =>
            SendAsync(HttpMethod.Post, path, body, bearer, _origin);

        /// <summary>A POST as if the page at <paramref name="origin"/> had sent it; null sends no Origin at all.</summary>
        public Task<HttpResponseMessage> PostFromAsync(string? origin, string path, object? body = null) =>
            SendAsync(HttpMethod.Post, path, body, bearer: null, origin);

        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, string? bearer, string? origin)
        {
            var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            if (bearer is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            }

            // A browser names the page on every request that is not a plain read.
            if (origin is not null && method != HttpMethod.Get)
            {
                request.Headers.Add("Origin", origin);
            }

            var sent = _cookies
                .Where(cookie => path == cookie.Value.Path || path.StartsWith(cookie.Value.Path + "/", StringComparison.Ordinal))
                .Select(cookie => $"{cookie.Key}={cookie.Value.Value}")
                .ToArray();
            if (sent.Length > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", sent));
            }

            var response = await _client.SendAsync(request);
            foreach (var setCookie in SetCookies(response))
            {
                var parts = setCookie.Split(';', StringSplitOptions.TrimEntries);
                var name = parts[0][..parts[0].IndexOf('=')];
                var value = parts[0][(parts[0].IndexOf('=') + 1)..];
                var cookiePath = parts.FirstOrDefault(part => part.StartsWith("path=", StringComparison.OrdinalIgnoreCase))?[5..] ?? "/";
                if (value.Length == 0)
                {
                    _cookies.Remove(name);
                }
                else
                {
                    _cookies[name] = (value, cookiePath);
                }
            }

            return response;
        }
    }
}
