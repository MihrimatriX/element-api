using System.Buffers;
using System.IO.Pipelines;
using System.Security.Cryptography;

namespace Element.Science.Http;

/// <summary>
/// UTF-8 text or its compressed form in pooled blocks. One array per answer would be up to 1.6 MB, which the garbage
/// collector frees late; blocks go straight to the next answer.
/// </summary>
public sealed class PooledBytes : IDisposable
{
    /// <summary>Compressors write better with large pieces, and Kestrel's minimum rate only works with them.</summary>
    public const int BlockSize = 64 * 1024;

    private const int HashLength = 24;

    private readonly PipeReader _blocks;

    /// <summary>Runs <paramref name="write"/> at once and keeps what it wrote.</summary>
    public PooledBytes(Action<PipeWriter> write)
    {
        // Nobody reads while this is written, so the writer must never wait for a reader (threshold 0): it would wait for ever.
        var pipe = new Pipe(new PipeOptions(minimumSegmentSize: BlockSize, pauseWriterThreshold: 0));
        write(pipe.Writer);
        pipe.Writer.Complete();
        pipe.Reader.TryRead(out var written);

        _blocks = pipe.Reader;
        Content = written.Buffer;
    }

    /// <summary>The bytes. Gone after <see cref="Dispose"/>.</summary>
    public ReadOnlySequence<byte> Content { get; }

    /// <summary>The first 24 hexadecimal digits of the SHA-256 of the bytes.</summary>
    public string Hash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var block in Content)
            hash.AppendData(block.Span);
        return Convert.ToHexString(hash.GetHashAndReset())[..HashLength];
    }

    /// <summary>Gives the blocks back to the pool.</summary>
    public void Dispose() => _blocks.Complete();
}
