using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Element.Services.IntegrationTests.Infrastructure;

/// <summary>
/// Keeps what Testcontainers logs (the docker build output among it) in memory, so a fixture can put the
/// last lines into its failure message. "dotnet test" does not print logger output on its own.
/// </summary>
internal sealed class BufferingLogger : ILogger
{
    private const int MaxLines = 400;

    private readonly ConcurrentQueue<string> _lines = new();

    /// <summary>No scopes are tracked; the returned handle does nothing.</summary>
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    /// <summary>Every level is kept: Testcontainers writes the build output at trace level.</summary>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <summary>Stores the formatted message (and the exception text, when there is one), dropping the oldest lines past the cap.</summary>
    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var text = formatter(state, exception).TrimEnd();
        if (exception is not null)
        {
            text = $"{text} {exception.Message}".Trim();
        }

        if (text.Length == 0)
        {
            return;
        }

        _lines.Enqueue(text);
        while (_lines.Count > MaxLines && _lines.TryDequeue(out _))
        {
        }
    }

    /// <summary>The last <paramref name="count"/> stored lines, oldest first, one per line.</summary>
    public string Tail(int count) => string.Join('\n', _lines.TakeLast(count));
}
