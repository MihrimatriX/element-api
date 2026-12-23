using System.Diagnostics;
using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// What a revocation does when the gateway's Redis is away. Writing the mark to a real Redis, and the gateway
/// reading it, is covered in GatewayApiKeyIntegrationTests.
/// </summary>
public class RedisGatewayKeyCacheTests
{
    private static readonly SecretHash KeyHash = SecretHash.Of("ele_live_00000000000000000000000000000000");

    [Fact]
    public async Task MarkRevokedAsync_ReturnsSoonAndOnlyWarns_WhenRedisCannotBeReached()
    {
        // Port 1: nothing listens there. Revoking a key must neither fail nor hang on that.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["RedisConnection"] = "127.0.0.1:1" })
            .Build();
        var logger = new RecordingLogger();
        await using var gatewayKeys = new RedisGatewayKeyCache(configuration, logger);

        var started = Stopwatch.StartNew();
        await gatewayKeys.MarkRevokedAsync([KeyHash]);
        await gatewayKeys.MarkRevokedAsync([KeyHash]);

        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        logger.Warnings.Should().HaveCount(2);
        logger.Warnings.Should().OnlyContain(message => message.Contains("1 revoked API keys") && !message.Contains(KeyHash.Value));
    }

    [Fact]
    public async Task MarkRevokedAsync_DoesNotOpenAConnection_WhenThereIsNothingToMark()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["RedisConnection"] = "127.0.0.1:1" })
            .Build();
        var logger = new RecordingLogger();
        await using var gatewayKeys = new RedisGatewayKeyCache(configuration, logger);

        await gatewayKeys.MarkRevokedAsync([]);

        logger.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task MarkSessionsEndedAsync_ReturnsSoonAndOnlyWarns_WhenRedisCannotBeReached()
    {
        // Signing out and changing a password must work while Redis is away: the session is gone from the
        // database either way, and the answer says that the mark is still owed.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RedisConnection"] = "127.0.0.1:1",
                ["JwtSettings:ExpiryMinutes"] = "15",
            })
            .Build();
        var logger = new RecordingLogger();
        await using var gateway = new RedisGatewayKeyCache(configuration, logger);
        var sessionId = Guid.NewGuid();

        var started = Stopwatch.StartNew();
        var written = await gateway.MarkSessionsEndedAsync([sessionId]);
        var nothingToWrite = await gateway.MarkSessionsEndedAsync([]);

        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        written.Should().BeFalse();
        nothingToWrite.Should().BeTrue();
        gateway.EndedMarkLifetime.Should().Be(TimeSpan.FromMinutes(16.5));
        logger.Warnings.Should().ContainSingle()
            .Which.Should().Contain("1 ended web sessions").And.NotContain(sessionId.ToString());
    }

    private sealed class RecordingLogger : ILogger<RedisGatewayKeyCache>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                lock (Warnings)
                {
                    Warnings.Add(formatter(state, exception));
                }
            }
        }
    }
}
