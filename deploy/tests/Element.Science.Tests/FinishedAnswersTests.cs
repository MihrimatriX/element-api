using System.Buffers;
using Element.Science.Http;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Element.Science.Tests;

/// <summary>Who shares an answer, who has to wait and what is given up when memory is short.</summary>
public sealed class FinishedAnswersTests
{
    private const int Large = 100_000; // two blocks
    private const int Block = PooledBytes.BlockSize;

    [Fact]
    public async Task A_question_is_answered_once_however_many_ask()
    {
        var builds = 0;
        using var answers = new FinishedAnswers(new() { Builders = 1 });

        var uses = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(() => answers.GetAsync("list", () =>
        {
            Interlocked.Increment(ref builds);
            return Answer(Large);
        }, default).AsTask())));

        builds.Should().Be(1);
        uses.Select(use => use!.Answer).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task A_random_answer_is_nobody_elses_answer()
    {
        await using var services = new ServiceCollection().AddLogging().AddResponseCompression(_ => { })
            .AddSingleton(new FinishedAnswers(new())).BuildServiceProvider();
        async Task<byte> FirstByteOf(byte content)
        {
            var context = new DefaultHttpContext { RequestServices = services, Request = { Path = "/random" }, Response = { Body = new MemoryStream() } };
            await new Utf8Answer("application/json", target => target.Write(Enumerable.Repeat(content, Large).ToArray()), isFixed: false)
                .ExecuteResultAsync(new ActionContext { HttpContext = context });
            return ((MemoryStream)context.Response.Body).ToArray()[0];
        }

        (await FirstByteOf(1)).Should().Be(1);
        (await FirstByteOf(2)).Should().Be(2);
    }

    [Fact]
    public async Task Only_so_many_answers_are_built_at_once()
    {
        int running = 0, most = 0, built = 0;
        using var answers = new FinishedAnswers(new() { Builders = 2, LongestWait = Timeout.InfiniteTimeSpan });
        using var areBothBuilding = new CountdownEvent(2);
        using var mayFinish = new ManualResetEventSlim();
        async Task Ask(int number, Action? during = null)
        {
            using var use = await answers.GetAsync($"list {number}", () =>
            {
                InterlockedMax(ref most, Interlocked.Increment(ref running));
                during?.Invoke();
                Interlocked.Decrement(ref running);
                Interlocked.Increment(ref built);
                return Answer(Large);
            }, default);
        }

        // Threads of their own: how many of the pool's are free at the same time depends on the machine.
        var first = Enumerable.Range(0, 2).Select(number => Task.Factory.StartNew(() => Ask(number, () =>
        {
            areBothBuilding.Signal();
            mayFinish.Wait();
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();
        var isTogether = areBothBuilding.Wait(TimeSpan.FromSeconds(10));
        var others = Enumerable.Range(2, 28).Select(number => Ask(number)).ToArray(); // none of them may start yet
        var builtMeanwhile = Volatile.Read(ref built);
        mayFinish.Set();
        await Task.WhenAll([.. first, .. others]);

        isTogether.Should().BeTrue("two may build at the same time");
        builtMeanwhile.Should().Be(0, "two are building already");
        most.Should().Be(2);
        built.Should().Be(30);
    }

    [Fact]
    public async Task The_newest_request_waits_least()
    {
        var order = new List<string>();
        using var answers = new FinishedAnswers(new() { Builders = 1 });
        using var isBuilding = new ManualResetEventSlim();
        using var mayFinish = new ManualResetEventSlim();
        Task Ask(string name, Action? during = null) => Task.Run(async () => (await answers.GetAsync(name, () =>
        {
            during?.Invoke();
            lock (order)
                order.Add(name);
            return Answer(10);
        }, default))!.Dispose());

        var first = Ask("first", () =>
        {
            isBuilding.Set();
            mayFinish.Wait();
        });
        isBuilding.Wait();
        var second = answers.GetAsync("second", () => { order.Add("second"); return Answer(10); }, default).AsTask();
        var third = answers.GetAsync("third", () => { order.Add("third"); return Answer(10); }, default).AsTask();
        mayFinish.Set();
        await Task.WhenAll(first, second, third);

        order.Should().Equal("first", "third", "second");
    }

    [Fact]
    public async Task Memory_is_taken_from_the_answer_nobody_has_asked_for_longest()
    {
        using var answers = new FinishedAnswers(new() { AnswerBytes = 6 * Block }); // room for three
        async Task<bool> IsBuilt(string question)
        {
            var isBuilt = false;
            (await answers.GetAsync(question, () => { isBuilt = true; return Answer(Large); }, default))!.Dispose();
            return isBuilt;
        }

        foreach (var question in new[] { "a", "b", "c" })
            (await IsBuilt(question)).Should().BeTrue();
        (await IsBuilt("a")).Should().BeFalse("it is still there"); // and now b is the oldest
        (await IsBuilt("d")).Should().BeTrue();

        (await IsBuilt("a")).Should().BeFalse();
        (await IsBuilt("c")).Should().BeFalse();
        (await IsBuilt("d")).Should().BeFalse();
        (await IsBuilt("b")).Should().BeTrue();
    }

    [Fact]
    public async Task An_answer_somebody_reads_is_never_given_up()
    {
        using var answers = new FinishedAnswers(new() { AnswerBytes = 4 * Block });
        ValueTask<FinishedAnswers.Use?> Ask(string question, char content) => answers.GetAsync(question, () => Answer(Large, content), default);

        var a = await Ask("a", 'a');
        using var b = await Ask("b", 'b');
        (await Ask("c", 'c')).Should().BeNull("a and b are being read");
        (await Ask("small", 's')).Should().BeNull("this one is large as well");
        using (var small = await answers.GetAsync("tiny", () => Answer(Block), default))
            small.Should().NotBeNull("small answers have room without any memory for large ones");

        a!.Dispose();
        using var c = await Ask("c", 'c');
        c.Should().NotBeNull();
        b!.Answer.Body.Content.ToArray().Should().OnlyContain(letter => letter == 'b', "its blocks were not given to c");
    }

    [Fact]
    public async Task A_caller_who_leaves_while_waiting_takes_no_place_with_them()
    {
        using var answers = new FinishedAnswers(new() { Builders = 1 });
        using var isBuilding = new ManualResetEventSlim();
        using var mayFinish = new ManualResetEventSlim();
        var first = Task.Run(() => answers.GetAsync("first", () => { isBuilding.Set(); mayFinish.Wait(); return Answer(10); }, default).AsTask());
        isBuilding.Wait();
        using var leaves = new CancellationTokenSource();
        var second = answers.GetAsync("second", () => Answer(10), leaves.Token).AsTask();
        leaves.Cancel();
        mayFinish.Set();

        await second.Invoking(task => task).Should().ThrowAsync<OperationCanceledException>();
        await first;
        (await answers.GetAsync("third", () => Answer(10), default).AsTask().WaitAsync(TimeSpan.FromSeconds(5))).Should().NotBeNull();
    }

    [Fact]
    public async Task Nobody_waits_longer_than_the_limit_for_a_turn()
    {
        using var answers = new FinishedAnswers(new() { Builders = 1, LongestWait = TimeSpan.FromMilliseconds(100) });
        using var isBuilding = new ManualResetEventSlim();
        using var mayFinish = new ManualResetEventSlim();
        var first = Task.Run(() => answers.GetAsync("first", () => { isBuilding.Set(); mayFinish.Wait(); return Answer(10); }, default).AsTask());
        isBuilding.Wait();

        var second = await answers.GetAsync("second", () => Answer(10), default).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        mayFinish.Set();

        second.Should().BeNull();
        (await first).Should().NotBeNull("building itself has no limit");
        (await answers.GetAsync("second", () => Answer(10), default)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_builder_that_fails_gives_its_turn_back()
    {
        using var answers = new FinishedAnswers(new() { Builders = 1 });

        await answers.Invoking(all => all.GetAsync("broken", () => throw new InvalidDataException(), default).AsTask()).Should().ThrowAsync<InvalidDataException>();

        (await answers.GetAsync("next", () => Answer(10), default).AsTask().WaitAsync(TimeSpan.FromSeconds(5))).Should().NotBeNull();
    }

    private static FinishedAnswer Answer(int length, char content = 'x') =>
        FinishedAnswer.Build(target => target.Write(Enumerable.Repeat((byte)content, length).ToArray()), compression: null);

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)))
            Interlocked.CompareExchange(ref target, value, seen);
    }
}
