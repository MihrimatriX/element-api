using System.Net;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Gateway.Tests;

/// <summary>Pins the edge quota numbers so a change to <see cref="RateLimitPolicy"/> is always deliberate.</summary>
public class RateLimitPolicyTests
{
    [Fact]
    public void Resolve_Register_IsStricterThanOtherAuth()
    {
        var register = RateLimitPolicy.Resolve(Request(HttpMethods.Post, "/api/v1/auth/register"));
        var login = RateLimitPolicy.Resolve(Request(HttpMethods.Post, "/api/v1/auth/login"));

        register.PermitLimit.Should().Be(5);
        register.Window.Should().Be(TimeSpan.FromMinutes(1));
        register.PartitionKey.Should().StartWith("register:");

        login.PermitLimit.Should().Be(15);
        login.Window.Should().Be(TimeSpan.FromMinutes(1));
        login.PartitionKey.Should().StartWith("auth:");
    }

    [Theory]
    [InlineData("/api/v1/auth/password/forgot")]
    [InlineData("/api/v1/auth/email/send-verification")]
    public void Resolve_MailSendingEndpoints_ShareTheRegisterBucket(string path)
    {
        var policy = RateLimitPolicy.Resolve(Request(HttpMethods.Post, path));

        policy.PermitLimit.Should().Be(5);
        policy.PartitionKey.Should().StartWith("register:");
    }

    [Theory]
    [InlineData("/api/v1/auth/session/refresh")]
    [InlineData("/api/v1/auth/session/logout")]
    public void Resolve_RenewingOrEndingASession_DoesNotUseUpTheSignInBucket(string path)
    {
        // Every signed-in browser behind one address renews its session every quarter of an hour;
        // fifteen a minute would sign an office out. The refresh token cannot be guessed either.
        var policy = RateLimitPolicy.Resolve(Request(HttpMethods.Post, path));

        policy.PermitLimit.Should().Be(60);
        policy.Window.Should().Be(TimeSpan.FromSeconds(10));
        policy.PartitionKey.Should().StartWith("public:");
    }

    [Fact]
    public void Resolve_PublicApi_IsSixtyPerTenSeconds()
    {
        var get = RateLimitPolicy.Resolve(Request(HttpMethods.Get, "/api/v2/elements/fe"));

        get.PermitLimit.Should().Be(60);
        get.Window.Should().Be(TimeSpan.FromSeconds(10));
        get.PartitionKey.Should().StartWith("public:");
    }

    [Theory]
    [InlineData("/api/v1/auth/register")]
    [InlineData("/api/v1/auth/login")]
    [InlineData("/api/v2/elements/fe")]
    public void Resolve_CountsAnIpv6Network_NotEachOfItsAddresses(string path)
    {
        string BucketOf(string client) => RateLimitPolicy.Resolve(Request(HttpMethods.Post, path, client)).PartitionKey;

        BucketOf("2001:db8:1:2::1").Should().Be(BucketOf("2001:db8:1:2:ffff::99"));
        BucketOf("2001:db8:1:2::1").Should().NotBe(BucketOf("2001:db8:1:3::1"));
    }

    [Fact]
    public void LiveStream_IsCountedWhileOpen_TwentyPerIp_AndAClosedStreamFreesItsPlace()
    {
        using var limiter = RateLimitPolicy.CreateLimiter();
        var open = Enumerable.Range(0, RateLimitPolicy.StreamConnectionsPerIp)
            .Select(_ => limiter.AttemptAcquire(Request(HttpMethods.Get, RateLimitPolicy.StreamPath)))
            .ToList();
        open.Should().OnlyContain(lease => lease.IsAcquired);

        using (var oneTooMany = limiter.AttemptAcquire(Request(HttpMethods.Get, RateLimitPolicy.StreamPath)))
        {
            oneTooMany.IsAcquired.Should().BeFalse();
        }

        // Another address has places of its own, and ordinary requests of the busy address still pass.
        using var otherAddress = limiter.AttemptAcquire(Request(HttpMethods.Get, RateLimitPolicy.StreamPath, "203.0.113.51"));
        using var board = limiter.AttemptAcquire(Request(HttpMethods.Get, "/api/v1/market/board"));
        otherAddress.IsAcquired.Should().BeTrue();
        board.IsAcquired.Should().BeTrue();

        open[0].Dispose();
        using var afterOneClosed = limiter.AttemptAcquire(Request(HttpMethods.Get, RateLimitPolicy.StreamPath));
        afterOneClosed.IsAcquired.Should().BeTrue();

        open.ForEach(lease => lease.Dispose());
    }

    [Fact]
    public void ScienceAnswers_AreCountedWhileOpen_PerNetwork_ApartFromEverythingElse()
    {
        RateLimitPolicy.ScienceAnswersPerIp.Should().Be(40, "gateway.md and science-service name the same number");
        using var limiter = RateLimitPolicy.CreateLimiter();
        string[] requests = ["/api/v2", "/api/v2/elements", "/API/V2/Compounds"];
        var open = Enumerable.Range(0, RateLimitPolicy.ScienceAnswersPerIp)
            .Select(i => limiter.AttemptAcquire(Request(i % 2 == 0 ? HttpMethods.Get : HttpMethods.Head, requests[i % 3], $"2001:db8:1:2::{i + 1}")))
            .ToList();
        open.Should().OnlyContain(lease => lease.IsAcquired);

        bool Passes(string path, string client)
        {
            using var lease = limiter.AttemptAcquire(Request(HttpMethods.Get, path, client));
            return lease.IsAcquired;
        }

        Passes("/api/v2/elements/fe", "2001:db8:1:2:ffff::99").Should().BeFalse("it is the same /64 network");
        Passes("/api/v2/elements/fe", "2001:db8:1:3::1").Should().BeTrue("another network has places of its own");
        Passes("/api/v1/market/board", "2001:db8:1:2::1").Should().BeTrue("only the scientific API is meant");
        Passes(RateLimitPolicy.StreamPath, "2001:db8:1:2::1").Should().BeTrue("live streams have places of their own");

        open[0].Dispose();
        Passes("/api/v2/elements/fe", "2001:db8:1:2::1").Should().BeTrue("an answer that was read frees its place");
        open.ForEach(lease => lease.Dispose());
    }

    [Fact]
    public void OrdinaryRequests_HaveNoOpenConnectionLimit()
    {
        using var limiter = RateLimitPolicy.CreateLimiter();

        // More than either limit for open answers, all held at once: only the window (60 / 10 s) applies to them.
        var held = Enumerable.Range(0, RateLimitPolicy.ScienceAnswersPerIp + 5)
            .Select(_ => limiter.AttemptAcquire(Request(HttpMethods.Get, "/api/v1/market/board")))
            .ToList();

        held.Should().OnlyContain(lease => lease.IsAcquired);
        held.ForEach(lease => lease.Dispose());
    }

    [Fact]
    public async Task WriteRejectionAsync_ForALiveStream_SaysWhatElseToRead()
    {
        using var limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 0 });
        using var granted = limiter.AttemptAcquire();
        using var rejected = limiter.AttemptAcquire();
        var context = Request(HttpMethods.Get, RateLimitPolicy.StreamPath);
        context.RequestServices = new ServiceCollection().BuildServiceProvider();
        context.Response.Body = new MemoryStream();

        await RateLimitPolicy.WriteRejectionAsync(
            new OnRejectedContext { HttpContext = context, Lease = rejected }, CancellationToken.None);

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        body.Should().Contain("/api/v1/market/board");
        context.Response.ContentType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task WriteRejectionAsync_TellsTheClientWhenToRetry()
    {
        using var limiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = 1,
            Window = TimeSpan.FromSeconds(10),
            QueueLimit = 0,
        });
        using var granted = limiter.AttemptAcquire();
        using var rejected = limiter.AttemptAcquire();
        var context = Request(HttpMethods.Get, "/api/v2/elements/fe");
        context.RequestServices = new ServiceCollection().BuildServiceProvider();
        context.Response.Body = new MemoryStream();

        await RateLimitPolicy.WriteRejectionAsync(
            new OnRejectedContext { HttpContext = context, Lease = rejected }, CancellationToken.None);

        rejected.IsAcquired.Should().BeFalse();
        int.Parse(context.Response.Headers.RetryAfter.ToString()).Should().BeInRange(1, 10);
        context.Response.ContentType.Should().Be("application/problem+json");
        context.Response.Body.Position = 0;
        (await new StreamReader(context.Response.Body).ReadToEndAsync()).Should().NotContain(
            "still open", "closing answers does not help against a full window");
    }

    private static DefaultHttpContext Request(string method, string path, string clientIp = "203.0.113.50")
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(clientIp);
        context.Request.Method = method;
        context.Request.Path = path;
        return context;
    }
}
