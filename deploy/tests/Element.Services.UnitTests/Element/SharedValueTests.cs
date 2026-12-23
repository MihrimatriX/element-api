using Element.Services.Element.Infrastructure.Caching;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Element.Services.UnitTests.Element;

/// <summary>
/// One load for everybody: however many readers arrive while a value is missing, too old or being loaded, the
/// database is asked once. A database that fails or does not answer costs the readers at most a second as long as the
/// value from before is young enough, and is reported when it is not.
/// </summary>
public class SharedValueTests
{
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FiveSeconds = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);

    // For what must happen without the clock being moved. A test that waits this long has failed.
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private readonly ManualClock _clock = new();
    private readonly SourceOfNumbers _source = new();

    [Fact]
    public async Task ReadersThatArriveTogether_WaitForOneLoad()
    {
        var shared = Shared();
        _source.Hangs = true;

        var readers = Enumerable.Range(0, 200).Select(_ => Task.Run(() => shared.GetAsync())).ToList();
        await _source.WasAskedAsync(times: 1);
        _clock.Advance(TimeSpan.FromSeconds(4));
        readers.Add(shared.GetAsync());
        _source.Answer(7);

        (await Task.WhenAll(readers).WaitAsync(Soon)).Should().OnlyContain(value => value == 7);
        _source.Asked.Should().Be(1);
    }

    [Fact]
    public async Task AValue_IsSharedUntilItIsTooOld_AndThenReadAgain()
    {
        var shared = Shared();

        (await shared.GetAsync()).Should().Be(1);
        _clock.Advance(TimeSpan.FromSeconds(4.9));
        (await shared.GetAsync()).Should().Be(1);
        _clock.Advance(TimeSpan.FromSeconds(0.1));
        (await shared.GetAsync()).Should().Be(2);
    }

    [Fact]
    public async Task TheAgeOfAValue_CountsFromTheStartOfItsLoad_BecauseTheRowsMayHaveChangedSince()
    {
        var shared = Shared();
        _source.Hangs = true;
        var reader = shared.GetAsync();
        await _source.WasAskedAsync(times: 1);
        _clock.Advance(TimeSpan.FromSeconds(4));
        _source.Answer(7);
        (await reader.WaitAsync(Soon)).Should().Be(7);
        _source.Hangs = false;

        _clock.Advance(OneSecond);

        (await shared.GetAsync()).Should().Be(2);
    }

    [Fact]
    public async Task WithoutAnEarlierValue_AFailedLoadIsReported_ButNotRemembered()
    {
        var shared = Shared();
        _source.Fails = true;
        await shared.Invoking(value => value.GetAsync()).Should().ThrowAsync<InvalidOperationException>();

        _source.Fails = false;
        (await shared.GetAsync()).Should().Be(2);
    }

    [Fact]
    public async Task AReaderThatGivesUp_DoesNotStopTheLoadForTheOthers()
    {
        var shared = Shared();
        _source.Hangs = true;
        using var impatient = new CancellationTokenSource();
        var gaveUp = shared.GetAsync(impatient.Token);
        var stayed = shared.GetAsync();
        await _source.WasAskedAsync(times: 1);

        await impatient.CancelAsync();
        await FluentActions.Awaiting(() => gaveUp).Should().ThrowAsync<OperationCanceledException>();
        _source.Answer(7);

        (await stayed.WaitAsync(Soon)).Should().Be(7);
    }

    [Fact]
    public async Task WithoutAnEarlierValue_ALoadThatHangs_IsGivenUpAfterFiveSeconds_AndTheNextReaderStartsANewOne()
    {
        var shared = Shared();
        _source.Hangs = true;
        var reader = shared.GetAsync();
        await _source.WasAskedAsync(times: 1);

        _clock.Advance(FiveSeconds);

        // Not as a cancellation: nobody cancelled anything, and callers treat a cancellation as "the visitor left".
        await FluentActions.Awaiting(() => reader.WaitAsync(Soon)).Should().ThrowAsync<TimeoutException>().WithMessage("*five numbers*");
        _source.LastToken.IsCancellationRequested.Should().BeTrue("the query must end too, not only the waiting for it");
        _source.Hangs = false;
        (await shared.GetAsync().WaitAsync(Soon)).Should().Be(2);
    }

    [Fact]
    public async Task WhileALoadHangs_TheReadersGetTheValueFromBefore_AfterASecondAtMost()
    {
        var shared = await SharedWithAnOldValueAsync();
        _source.Hangs = true;

        var first = shared.GetAsync();
        await _source.WasAskedAsync(times: 2);
        first.IsCompleted.Should().BeFalse("a database that answers in time gives everybody the new value");
        _clock.Advance(OneSecond);
        (await first.WaitAsync(Soon)).Should().Be(1);

        // Whoever comes now knows that the load is slow and does not wait at all.
        (await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => shared.GetAsync())).WaitAsync(Soon)).Should().OnlyContain(value => value == 1);
        _source.Asked.Should().Be(2);

        // The answer still counts when it comes.
        _source.Answer(7);
        await UntilAsync(async () => await shared.GetAsync() == 7);
    }

    [Fact]
    public async Task WhileTheLoadsFail_NobodyWaits_AndTheSourceIsAskedOnceASecond()
    {
        var shared = await SharedWithAnOldValueAsync();
        _source.Fails = true;

        for (var second = 1; second <= 10; second++)
        {
            await UntilAsync(async () => await shared.GetAsync().WaitAsync(Soon) == 1 && _source.Asked == 1 + second);
            for (var reader = 0; reader < 5; reader++)
            {
                await Task.Delay(1); // the failed load has ended by now, or ends in between
                (await shared.GetAsync().WaitAsync(Soon)).Should().Be(1);
            }

            _source.Asked.Should().Be(1 + second);
            _clock.Advance(OneSecond);
        }

        _source.Fails = false;
        await UntilAsync(async () => await shared.GetAsync() > 1);
    }

    [Fact]
    public async Task AfterALoadThatHung_NobodyWaitsForTheNextOne()
    {
        var shared = await SharedWithAnOldValueAsync();
        _source.Hangs = true;
        var first = shared.GetAsync();
        await _source.WasAskedAsync(times: 2);
        _clock.Advance(FiveSeconds);
        (await first.WaitAsync(Soon)).Should().Be(1);

        // The next load is a look whether the database is back; it hangs as well.
        await UntilAsync(async () => await shared.GetAsync().WaitAsync(Soon) == 1 && _source.Asked == 3);
        (await shared.GetAsync().WaitAsync(Soon)).Should().Be(1);
    }

    [Fact]
    public async Task AValueFromBefore_IsServedForAMinute_AndThenTheFailureIsShown()
    {
        var shared = await SharedWithAnOldValueAsync();
        _source.Fails = true;

        _clock.Advance(OneMinute - FiveSeconds - OneSecond);
        (await shared.GetAsync()).Should().Be(1);
        _clock.Advance(OneSecond);

        await shared.Invoking(value => value.GetAsync()).Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>A value that was read once and has just become too old.</summary>
    private async Task<SharedValue<int>> SharedWithAnOldValueAsync()
    {
        var shared = Shared();
        await shared.GetAsync();
        _clock.Advance(FiveSeconds);
        return shared;
    }

    private SharedValue<int> Shared() => new("five numbers", _source.ReadAsync, FiveSeconds, OneMinute, _clock, NullLogger.Instance);

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var deadline = new CancellationTokenSource(Soon);
        while (!await condition())
        {
            await Task.Delay(5, deadline.Token);
        }
    }

    /// <summary>
    /// Answers 1, 2, 3 …, or fails, or does not answer. When it hangs it does not react to a cancellation either, like
    /// a driver that waits for a server which has gone silent.
    /// </summary>
    private sealed class SourceOfNumbers
    {
        private readonly TaskCompletionSource<int> _late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _asked;

        public volatile bool Hangs;
        public volatile bool Fails;

        public int Asked => Volatile.Read(ref _asked);

        public CancellationToken LastToken { get; private set; }

        public void Answer(int value) => _late.SetResult(value);

        public Task<int> ReadAsync(CancellationToken ct)
        {
            LastToken = ct;
            var number = Interlocked.Increment(ref _asked);
            return Hangs ? _late.Task
                : Fails ? Task.FromException<int>(new InvalidOperationException("The database is down."))
                : Task.FromResult(number);
        }

        public Task WasAskedAsync(int times) => UntilAsync(() => Task.FromResult(Asked >= times));
    }
}
