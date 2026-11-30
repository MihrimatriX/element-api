using Element.Shared.Sessions;
using FluentAssertions;

namespace Element.Services.UnitTests.Shared;

/// <summary>
/// The parts of the web session that identity-service and the gateway must agree on. The values are pinned:
/// a change here changes cookies that browsers already hold and marks that are already in Redis.
/// </summary>
public class WebSessionTests
{
    [Fact]
    public void Cookies_AreNamedAndScoped_SoTheRefreshTokenOnlyTravelsToTheSessionEndpoints()
    {
        WebSession.AccessCookieName.Should().Be("element_session");
        WebSession.RefreshCookieName.Should().Be("element_refresh");
        WebSession.AccessCookiePath.Should().Be("/api/v1");
        WebSession.RefreshCookiePath.Should().Be("/api/v1/auth/session");
        WebSession.RefreshCookiePath.Should().StartWith(WebSession.AccessCookiePath + "/");
    }

    [Fact]
    public void EndedMark_IsAddressedByTheSessionId()
    {
        var sessionId = Guid.Parse("11111111-2222-3333-4444-555555555555");

        WebSession.EndedMarkRedisKey(sessionId).Should().Be("session:11111111-2222-3333-4444-555555555555");
        WebSession.EndedMark.Should().Be("ended");
    }

    [Fact]
    public void EndedMark_OutlivesEveryAccessTokenOfTheSession()
    {
        var accessTokenLifetime = TimeSpan.FromMinutes(15);

        // A token is accepted until its lifetime plus the clock skew; the mark must still be there then.
        WebSession.EndedMarkLifetime(accessTokenLifetime)
            .Should().BeGreaterThan(accessTokenLifetime + WebSession.ClockSkew);
    }
}
