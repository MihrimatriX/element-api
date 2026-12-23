using System.Net;
using Element.Gateway.Callers;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using StackExchange.Redis;

namespace Element.Gateway.Tests;

/// <summary>
/// The order of the middleware in Program.cs is part of the protection: whoever is refused further down must
/// already have been counted, or refusals would be free and guessing would be unlimited.
/// </summary>
public sealed class PipelineOrderTests : IDisposable
{
    private readonly FakeKeyDirectory _identity = new(owner: null);
    private readonly WebApplicationFactory<Program> _gateway;

    public PipelineOrderTests() => _gateway = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Mock.Of<IConnectionMultiplexer>());
            services.AddSingleton<IRememberedKeys>(new FakeCallerStore());
            services.AddSingleton<IApiKeyDirectory>(_identity);
        }));

    [Fact]
    public async Task GuessingKeys_EndsAtThePerIpLimit_BeforeIdentityIsAsked()
    {
        var answers = await SendAsync(RateLimitPolicy.PublicPermitLimit + 5, () =>
        {
            var guess = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders");
            guess.Headers.Add("X-API-Key", $"ele_live_{Guid.NewGuid():N}");
            return guess;
        });

        answers.Take(RateLimitPolicy.PublicPermitLimit).Should().OnlyContain(status => status == HttpStatusCode.Unauthorized);
        answers.Skip(RateLimitPolicy.PublicPermitLimit).Should().OnlyContain(status => status == HttpStatusCode.TooManyRequests);
        _identity.Asked.Should().Be(RateLimitPolicy.PublicPermitLimit);
    }

    [Fact]
    public async Task RequestsForgedByAnotherSite_CountAgainstTheirSender()
    {
        var answers = await SendAsync(RateLimitPolicy.AuthPermitLimit + 1, () =>
        {
            var forged = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login");
            forged.Headers.Add("Sec-Fetch-Site", "cross-site");
            forged.Headers.Add("Origin", "https://evil.example");
            return forged;
        });

        answers.SkipLast(1).Should().OnlyContain(status => status == HttpStatusCode.Forbidden);
        answers.Last().Should().Be(HttpStatusCode.TooManyRequests);
    }

    public void Dispose() => _gateway.Dispose();

    private async Task<List<HttpStatusCode>> SendAsync(int times, Func<HttpRequestMessage> next)
    {
        var client = _gateway.CreateClient();
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < times; i++)
        {
            using var request = next();
            using var response = await client.SendAsync(request);
            answers.Add(response.StatusCode);
        }

        return answers;
    }
}
