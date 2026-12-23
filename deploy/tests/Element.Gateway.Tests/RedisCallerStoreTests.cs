using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using Element.Gateway.Adapters;
using Element.Gateway.Callers;
using Element.Shared.ApiKeys;
using Element.Shared.Sessions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Element.Gateway.Tests;

/// <summary>
/// The guarantees the gateway takes from Redis, on a real one (the image docker-compose.yml runs): a revocation
/// is never overwritten, every counter expires, and requests counted at the same time are all counted.
/// </summary>
public sealed class RedisCallerStoreTests(RedisCallerStoreTests.RedisServer server) : IClassFixture<RedisCallerStoreTests.RedisServer>
{
    private static readonly ApiKeyOwner Owner = new(Guid.Parse("3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11"), 10);

    private RedisCallerStore Store => new(server.Connection!, NullLogger<RedisCallerStore>.Instance);

    private IDatabase Database => server.Connection!.GetDatabase();

    [DockerFact]
    public async Task AConfirmedKey_IsRememberedForHalfAMinute_WhereIdentityCanMarkIt()
    {
        var key = NewKey();

        await Store.RememberAsync(key, Owner);

        (await Store.FindAsync(key)).Should().Be(new RememberedKey.Confirmed(Owner));
        (await Database.KeyTimeToLiveAsync(ApiKeyCacheEntry.RedisKey(key.Hash)))!.Value
            .Should().BeCloseTo(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5));
    }

    [DockerFact]
    public async Task ARevocation_IsNotOverwrittenByAConfirmation()
    {
        var key = NewKey();
        await Database.StringSetAsync(ApiKeyCacheEntry.RedisKey(key.Hash), ApiKeyCacheEntry.Revoked);

        await Store.RememberAsync(key, Owner);

        (await Store.FindAsync(key)).Should().Be(new RememberedKey.Revoked());
    }

    [DockerTheory]
    [InlineData(null)]
    [InlineData("{\"UserId\":\"3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11\",\"IsActive\":true,\"RateLimitTps\":15}")]
    [InlineData("active:not-a-guid:10")]
    [InlineData("active:3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11:0")]
    [InlineData("active:00000000-0000-0000-0000-000000000000:10")]
    public async Task WhateverElseIsStored_ProvesNothing(string? stored)
    {
        var key = NewKey();
        if (stored is not null)
            await Database.StringSetAsync(ApiKeyCacheEntry.RedisKey(key.Hash), stored);

        (await Store.FindAsync(key)).Should().BeNull();
    }

    [DockerFact]
    public async Task ASession_IsEnded_WhenIdentityLeftItsMark()
    {
        var ended = Guid.NewGuid();
        await Database.StringSetAsync(WebSession.EndedMarkRedisKey(ended), WebSession.EndedMark);

        (await Store.ContainsAsync(ended)).Should().BeTrue();
        (await Store.ContainsAsync(Guid.NewGuid())).Should().BeFalse();
    }

    [DockerFact]
    public async Task RequestsAtTheSameTime_AreAllCounted_EachOnce()
    {
        var caller = Guid.NewGuid().ToString("N");

        var counts = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Store.AddAsync(caller, 1_000)));

        counts.Should().BeEquivalentTo(Enumerable.Range(1, 200).Select(count => (long)count));
        (await Store.AddAsync(caller, 1_001)).Should().Be(1, "another second is another counter");
    }

    [DockerFact]
    public async Task ACounter_ExpiresWithItsSecond_EvenOneThatWasLeftBehindWithoutAnExpiry()
    {
        var caller = Guid.NewGuid().ToString("N");
        RedisKey counter = $"ratelimit:{caller}:1000";
        // What a gateway leaves behind that stops between INCR and EXPIRE.
        await Database.StringSetAsync(counter, 4);

        (await Store.AddAsync(caller, 1_000)).Should().Be(5);

        (await Database.KeyTimeToLiveAsync(counter))!.Value.Should().BePositive().And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(2));
    }

    [DockerFact]
    public async Task CountingAndExpiring_IsOneTransaction()
    {
        var before = await ExecCallsAsync();

        await Store.AddAsync(Guid.NewGuid().ToString("N"), 1_000);

        (await ExecCallsAsync()).Should().Be(before + 1);
    }

    [Fact]
    public async Task ARedisThatIsAway_IsUnavailable_WhateverWasAsked()
    {
        var away = new Mock<IConnectionMultiplexer>();
        away.Setup(redis => redis.GetDatabase(It.IsAny<int>(), It.IsAny<object>()))
            .Throws(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));
        var store = new RedisCallerStore(away.Object, NullLogger<RedisCallerStore>.Instance);

        await store.Invoking(redis => redis.FindAsync(NewKey())).Should().ThrowAsync<UnavailableException>();
        await store.Invoking(redis => redis.RememberAsync(NewKey(), Owner)).Should().ThrowAsync<UnavailableException>();
        await store.Invoking(redis => redis.ContainsAsync(Guid.NewGuid())).Should().ThrowAsync<UnavailableException>();
        await store.Invoking(redis => redis.AddAsync("caller", 1)).Should().ThrowAsync<UnavailableException>();
    }

    private static ApiKey NewKey() => ApiKey.Parse($"ele_live_{Guid.NewGuid():N}")!;

    private async Task<long> ExecCallsAsync()
    {
        var endpoint = server.Connection!.GetEndPoints().Single();
        var statistics = await server.Connection.GetServer(endpoint).InfoAsync("commandstats");
        var exec = statistics.SelectMany(section => section).FirstOrDefault(line => line.Key == "cmdstat_exec").Value;
        return exec is null ? 0 : long.Parse(exec.Split(',')[0]["calls=".Length..]);
    }

    /// <summary>One throwaway Redis for the class; none where there is no Docker, and then the tests are skipped.</summary>
    public sealed class RedisServer : IAsyncLifetime
    {
        private RedisContainer? _container;

        public IConnectionMultiplexer? Connection { get; private set; }

        public async Task InitializeAsync()
        {
            if (!DockerFactAttribute.DockerIsUp)
                return;

            _container = new RedisBuilder("redis:7-alpine").Build();
            await _container.StartAsync();
            // These tests ask what Redis holds, not how fast it answers: a busy build machine must not fail them.
            Connection = await ConnectionMultiplexer.ConnectAsync($"{_container.GetConnectionString()},allowAdmin=true,asyncTimeout=30000");
        }

        public async Task DisposeAsync()
        {
            if (Connection is not null)
                await Connection.DisposeAsync();
            if (_container is not null)
                await _container.DisposeAsync();
        }
    }
}

/// <summary>A test that needs Docker. It is skipped, and says so, on a machine without one; CI has it.</summary>
public sealed class DockerFactAttribute : FactAttribute
{
    internal const string Reason = "Needs Docker for a real Redis.";

    internal static readonly bool DockerIsUp = TestcontainersSettings.OS.DockerEndpointAuthConfig is not null;

    public DockerFactAttribute() => Skip = DockerIsUp ? null : Reason;
}

/// <summary>The same for a theory.</summary>
public sealed class DockerTheoryAttribute : TheoryAttribute
{
    public DockerTheoryAttribute() => Skip = DockerFactAttribute.DockerIsUp ? null : DockerFactAttribute.Reason;
}
