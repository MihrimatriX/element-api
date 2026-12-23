using System.IO.Pipelines;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;

namespace Element.Science.Http;

/// <summary>A body as it goes over the wire: hashed, and compressed when <paramref name="Encoding"/> is not null.</summary>
public sealed record FinishedAnswer(PooledBytes Body, string Hash, string? Encoding)
{
    /// <summary>Writes the body and compresses it. The compressor (half a megabyte) is gone before anybody reads the answer.</summary>
    public static FinishedAnswer Build(Action<PipeWriter> write, ICompressionProvider? compression)
    {
        var plain = new PooledBytes(write);
        var hash = plain.Hash();
        if (compression == null)
            return new FinishedAnswer(plain, hash, null);

        using (plain)
        {
            var packed = new PooledBytes(target =>
            {
                using var compressor = compression.CreateStream(target.AsStream(leaveOpen: true));
                foreach (var block in plain.Content)
                    compressor.Write(block.Span);
            });
            return new FinishedAnswer(packed, hash, compression.EncodingName);
        }
    }
}

/// <summary>
/// The finished answers of this process. The data never changes while it runs, so everybody who asks the same question reads
/// the same bytes: four hundred readers of a full list cost one list. Bounded by <see cref="ServiceCapacity.AnswerBytes"/>.
/// </summary>
public sealed class FinishedAnswers(ServiceCapacity capacity) : IDisposable
{
    /// <summary>
    /// Up to this size an answer is neither shared nor counted: it is quick to build, and the number of open requests bounds
    /// how many there are. So small answers still work while slow readers hold all the memory for large ones.
    /// </summary>
    public const int SmallAnswer = PooledBytes.BlockSize;

    // The newest waits least. In a burst that takes seconds to work off, a visitor who comes now is not behind all of it.
    // No limit on the queue: ServiceCapacity.OpenRequests bounds who can wait here.
    private readonly ConcurrencyLimiter _builders = new(new()
    {
        PermitLimit = capacity.Builders,
        QueueLimit = int.MaxValue,
        QueueProcessingOrder = QueueProcessingOrder.NewestFirst,
    });

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Shared> _shared = []; // guarded by _lock, with everything in it
    private long _bytes;
    private long _clock;

    /// <summary>
    /// The answer to a question: the one in memory, or a new one. <paramref name="question"/> is everything the answer depends on.
    /// Dispose the result when the answer is sent. Null when its turn does not come in time, or when it is large and slow readers
    /// hold all the memory there is for that.
    /// </summary>
    public async ValueTask<Use?> GetAsync(string question, Func<FinishedAnswer> build, CancellationToken aborted)
    {
        if (Find(question) is { } known)
            return known;

        using var turn = await WaitForTurnAsync(aborted);
        // Somebody may have asked the same while this request waited.
        return Find(question) ?? (turn == null ? null : Keep(question, build()));
    }

    /// <inheritdoc />
    public void Dispose() => _builders.Dispose();

    private async ValueTask<RateLimitLease?> WaitForTurnAsync(CancellationToken aborted)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        patience.CancelAfter(capacity.LongestWait);
        try
        {
            return await _builders.AcquireAsync(1, patience.Token);
        }
        catch (OperationCanceledException) when (!aborted.IsCancellationRequested)
        {
            return null;
        }
    }

    private Use? Find(string question)
    {
        lock (_lock)
            return _shared.TryGetValue(question, out var shared) ? Take(shared) : null;
    }

    private Use? Keep(string question, FinishedAnswer answer)
    {
        if (answer.Body.Content.Length <= SmallAnswer)
            return new Use(answer, answer.Body.Dispose);

        lock (_lock)
        {
            // Two builders can work on the same question.
            if (_shared.TryGetValue(question, out var same))
            {
                answer.Body.Dispose();
                return Take(same);
            }

            var shared = new Shared(question, answer);
            while (_bytes + shared.Bytes > capacity.AnswerBytes)
            {
                if (_shared.Values.Where(kept => kept.Users == 0).MinBy(kept => kept.LastUse) is not { } unused)
                {
                    answer.Body.Dispose();
                    return null;
                }

                _shared.Remove(unused.Question);
                _bytes -= unused.Bytes;
                unused.Answer.Body.Dispose();
            }

            _shared.Add(question, shared);
            _bytes += shared.Bytes;
            return Take(shared);
        }
    }

    private Use Take(Shared shared)
    {
        shared.Users++;
        shared.LastUse = ++_clock;
        return new Use(shared.Answer, () =>
        {
            lock (_lock)
                shared.Users--;
        });
    }

    /// <summary>One request reading an answer. Its memory stays until <see cref="Dispose"/>.</summary>
    public sealed class Use(FinishedAnswer answer, Action release) : IDisposable
    {
        /// <summary>What to send.</summary>
        public FinishedAnswer Answer { get; } = answer;

        /// <inheritdoc />
        public void Dispose() => release();
    }

    private sealed class Shared(string question, FinishedAnswer answer)
    {
        public string Question { get; } = question;

        public FinishedAnswer Answer { get; } = answer;

        public long Bytes { get; } = (answer.Body.Content.Length / PooledBytes.BlockSize + 1) * PooledBytes.BlockSize;

        public int Users { get; set; }

        public long LastUse { get; set; }
    }
}
