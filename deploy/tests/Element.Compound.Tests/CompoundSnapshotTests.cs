using Element.Services.Compound.Infrastructure.Entities;
using Element.Services.Compound.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Element.Compound.Tests;

/// <summary>How often the product table is read, and what visitors get while it cannot be read.</summary>
public sealed class CompoundSnapshotTests : IDisposable
{
    // For what must happen without the clock being moved. A test that waits this long has failed.
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly DbContextOptions<CompoundDbContext> _database =
        new DbContextOptionsBuilder<CompoundDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private readonly ManualClock _clock = new();
    private readonly ServiceProvider _services;
    private readonly CompoundSnapshot _snapshot;
    private bool _databaseIsDown;
    private Action? _duringTheRead;
    private int _reads;

    public CompoundSnapshotTests()
    {
        _services = new ServiceCollection().AddTransient(_ => OpenDatabase()).BuildServiceProvider();
        _snapshot = new CompoundSnapshot(_services.GetRequiredService<IServiceScopeFactory>(), _clock, NullLogger<CompoundSnapshot>.Instance);
        Add("first");
    }

    [Fact]
    public async Task A_crowd_that_arrives_together_causes_one_read()
    {
        var lists = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => _snapshot.AllAsync(default))));

        lists.Should().OnlyContain(list => list.Count == 1);
        _reads.Should().Be(1);
    }

    [Fact]
    public async Task A_request_after_a_minute_starts_a_new_read_and_a_new_row_shows_when_it_ends()
    {
        await _snapshot.AllAsync(default);
        Add("second");

        _clock.Now += TimeSpan.FromSeconds(59);
        await _snapshot.AllAsync(default);
        await Task.Delay(50);
        _reads.Should().Be(1);

        _clock.Now += TimeSpan.FromSeconds(1);
        await UntilAsync(async () => (await _snapshot.AllAsync(default)).Count == 2);
        _reads.Should().Be(2);
    }

    [Fact]
    public async Task While_the_database_hangs_nobody_waits_for_it()
    {
        await _snapshot.AllAsync(default);
        _clock.Now += TimeSpan.FromMinutes(1);
        using var databaseAnswers = new ManualResetEventSlim();
        _duringTheRead = databaseAnswers.Wait;

        var visitors = Enumerable.Range(0, 50).Select(_ => Task.Run(() => _snapshot.AllAsync(default)));
        var lists = await Task.WhenAll(visitors).WaitAsync(Soon);

        lists.Should().OnlyContain(list => list.Count == 1);
        await UntilAsync(() => Task.FromResult(_reads == 2));
        databaseAnswers.Set();
    }

    [Fact]
    public async Task A_visitor_who_leaves_does_not_stop_the_read_the_others_wait_for()
    {
        using var visitor = new CancellationTokenSource();
        using var databaseAnswers = new ManualResetEventSlim();
        _duringTheRead = databaseAnswers.Wait;
        var leaves = Task.Run(() => _snapshot.AllAsync(visitor.Token));
        await UntilAsync(() => Task.FromResult(_reads == 1));
        var stays = Task.Run(() => _snapshot.AllAsync(default));

        await visitor.CancelAsync();
        databaseAnswers.Set();

        (await stays.WaitAsync(Soon)).Should().HaveCount(1);
        _reads.Should().Be(1);
        await FluentActions.Awaiting(() => leaves).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task While_the_database_is_down_the_last_list_is_served_and_one_request_in_ten_seconds_looks_again()
    {
        await _snapshot.AllAsync(default);
        _clock.Now += TimeSpan.FromMinutes(1);
        _databaseIsDown = true;

        for (var request = 0; request < 5; request++)
        {
            (await _snapshot.AllAsync(default)).Should().HaveCount(1);
            await Task.Delay(20);
        }

        _reads.Should().Be(2, "the first read and one that found the database down");
        _clock.Now += TimeSpan.FromSeconds(10);
        (await _snapshot.AllAsync(default)).Should().HaveCount(1);
        await UntilAsync(() => Task.FromResult(_reads == 3));
    }

    [Fact]
    public async Task Without_an_earlier_list_the_failure_is_shown_and_the_next_request_tries_again()
    {
        _databaseIsDown = true;
        var read = () => _snapshot.AllAsync(default);
        await read.Should().ThrowAsync<InvalidOperationException>();

        _databaseIsDown = false;
        (await _snapshot.AllAsync(default)).Should().HaveCount(1);
    }

    public void Dispose() => _services.Dispose();

    private CompoundDbContext OpenDatabase()
    {
        Interlocked.Increment(ref _reads);
        _duringTheRead?.Invoke();
        return _databaseIsDown ? throw new InvalidOperationException("The database is down.") : new CompoundDbContext(_database);
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var deadline = new CancellationTokenSource(Soon);
        while (!await condition())
        {
            await Task.Delay(5, deadline.Token);
        }
    }

    private void Add(string slug)
    {
        using var db = new CompoundDbContext(_database);
        db.Add(new ChemicalCompound { Id = Guid.NewGuid(), Slug = slug });
        db.SaveChanges();
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
