using System.Net;
using System.Net.Sockets;
using Element.Services.Identity.Core.Entities;
using Element.Services.Identity.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// Sending an account mail to an SMTP server that says no. Servers repeat the address in their refusal, and
/// neither the log nor an exception on its way to one may carry it.
/// </summary>
public sealed class AccountMailerTests : IDisposable
{
    private const string Recipient = "ada.lovelace@example.test";
    private static readonly AccountMail Mail = new(Recipient, "Reset your password", "a body with a secret link");

    private readonly RefusingSmtpServer _server = new();
    private readonly RecordingLogger _log = new();
    private readonly AccountMailer _mailer;

    public AccountMailerTests() => _mailer = new AccountMailer(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mail:Host"] = "127.0.0.1",
            ["Mail:Port"] = _server.Port.ToString(),
            ["Mail:From"] = "no-reply@element.example",
            ["Mail:EnableSsl"] = "false",
        }).Build(),
        _log);

    [Fact]
    public async Task A_refused_mail_in_the_background_is_logged_with_the_reason_and_without_the_address()
    {
        _mailer.SendInBackground(Mail);

        var line = await _log.FirstLine.WaitAsync(TimeSpan.FromSeconds(15));
        line.Should().Contain("Reset your password").And.Contain("MailboxUnavailable");
        line.Should().NotContain("ada.lovelace").And.NotContain("secret link");
    }

    [Fact]
    public async Task A_refused_mail_that_is_waited_for_is_reported_and_logged_without_the_address()
    {
        (await _mailer.SendAsync(Mail, CancellationToken.None)).Should().BeFalse();

        var line = await _log.FirstLine.WaitAsync(TimeSpan.FromSeconds(15));
        line.Should().Contain("Reset your password").And.Contain("MailboxUnavailable");
        line.Should().NotContain("ada.lovelace").And.NotContain("secret link");
    }

    [Fact]
    public async Task A_server_that_is_not_there_is_reported_like_a_refusal()
    {
        _server.Dispose();

        (await _mailer.SendAsync(Mail, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task A_caller_who_leaves_is_not_a_refusal()
    {
        var sending = () => _mailer.SendAsync(Mail, new CancellationToken(canceled: true));

        await sending.Should().ThrowAsync<OperationCanceledException>();
    }

    public void Dispose() => _server.Dispose();

    /// <summary>Takes any sender and refuses every recipient the way real servers do: naming it.</summary>
    private sealed class RefusingSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public RefusingSmtpServer()
        {
            _listener.Start();
            _ = ServeAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public void Dispose() => _listener.Dispose();

        private async Task ServeAsync()
        {
            using var client = await _listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream());
            await using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true, NewLine = "\r\n" };
            await writer.WriteLineAsync("220 test");
            while (await reader.ReadLineAsync() is { } command)
            {
                await writer.WriteLineAsync(command.StartsWith("RCPT", StringComparison.OrdinalIgnoreCase)
                    ? $"550 no such user {command["RCPT TO:".Length..]}"
                    : "250 ok");
            }
        }
    }

    private sealed class RecordingLogger : ILogger<AccountMailer>
    {
        private readonly TaskCompletionSource<string> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> FirstLine => _first.Task;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _first.TrySetResult($"{formatter(state, exception)} {exception}");
    }
}
