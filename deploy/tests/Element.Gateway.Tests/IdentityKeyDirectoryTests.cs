using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Element.Gateway.Adapters;
using Element.Gateway.Callers;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Element.Gateway.Tests;

/// <summary>How identity-service's HTTP answers are translated: an owner, nobody, or no answer at all.</summary>
public class IdentityKeyDirectoryTests
{
    private static readonly ApiKey Key = ApiKey.Parse(ApiKeyTests.Valid)!;
    // What identity-service says about a key it does not know (InternalKeysController).
    private const string NobodysKey = "Invalid or inactive API Key.";
    private static readonly Guid Account = Guid.Parse("3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11");

    [Fact]
    public async Task AnActiveKey_HasTheOwnerInTheAnswer_NotTheIdOfTheKey()
    {
        var identity = Answers(HttpStatusCode.OK, new { id = Guid.NewGuid(), userId = Account, isActive = true, rateLimitTps = 7 });

        (await FindAsync(identity)).Should().Be(new ApiKeyOwner(Account, 7));
    }

    [Fact]
    public async Task TheQuestion_CarriesTheRawKeyInTheBody_AndTheInternalKey()
    {
        HttpRequestMessage? asked = null;
        string? body = null;
        var identity = new Identity(async request =>
        {
            asked = request;
            body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { detail = NobodysKey }) };
        });

        await FindAsync(identity);

        asked!.Method.Should().Be(HttpMethod.Post);
        asked.RequestUri.Should().Be("http://identity.test/api/v1/internal/api-keys/validate");
        asked.Headers.GetValues("INTERNAL_API_KEY").Should().Equal("the-internal-key");
        body.Should().Be($$"""{"rawKey":"{{ApiKeyTests.Valid}}"}""");
    }

    [Fact]
    public async Task AnUnknownKey_AndAnInactiveOne_HaveNoOwner()
    {
        (await FindAsync(Answers(HttpStatusCode.Unauthorized, new { detail = NobodysKey }))).Should().BeNull();
        (await FindAsync(Answers(HttpStatusCode.OK, new { userId = Account, isActive = false, rateLimitTps = 10 }))).Should().BeNull();
    }

    [Theory]
    // identity-service has one status for two refusals; only the text says which. This one is about the gateway.
    [InlineData(HttpStatusCode.Unauthorized, """{"status":401,"detail":"INTERNAL_API_KEY required."}""")]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.Forbidden, """{"status":403,"detail":"Invalid or inactive API Key."}""")]
    public async Task ARefusalOfTheGatewayItself_IsAnOutage_AndTheLogSaysWhatToRepair(HttpStatusCode status, string body)
    {
        var log = new LogLines();

        await ShouldBeUnavailableAsync(new Identity(_ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/problem+json"),
        })), log);

        log.Lines.Should().ContainSingle().Which.Should().StartWith("Error: ")
            .And.Contain("INTERNAL_API_KEY must be the same").And.NotContain(Key.Raw).And.NotContain("the-internal-key");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    // Wrong address, too many questions, a question it did not understand: none of them says the key is bad.
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task AnAnswerThatIsNotAboutTheKey_IsAnOutage(HttpStatusCode status) =>
        await ShouldBeUnavailableAsync(Answers(status, new { }));

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("<html>")]
    [InlineData("""{"id":"3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11","isActive":true,"rateLimitTps":10}""")] // no owner
    [InlineData("""{"userId":"3f2c1d9e-8f5b-4c1a-9a57-0d6f0b1c2e11","isActive":true}""")]                // no quota
    public async Task AnAnswerThatNamesNobody_IsAnOutage(string body) =>
        await ShouldBeUnavailableAsync(new Identity(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        })));

    [Fact]
    public async Task AnIdentityThatCannotBeReached_IsAnOutage_AndTheLogNamesNoKey()
    {
        var log = new LogLines();

        await ShouldBeUnavailableAsync(new Identity(_ => throw new HttpRequestException("connection refused")), log);

        log.Lines.Should().ContainSingle().Which.Should().Contain("connection refused")
            .And.NotContain(Key.Raw).And.NotContain(Key.Hash);
    }

    [Fact]
    public async Task ACallerThatLeft_IsNotAnOutage()
    {
        using var left = new CancellationTokenSource();
        var log = new LogLines();
        var identity = new Identity(async _ =>
        {
            await left.CancelAsync();
            await Task.Delay(Timeout.Infinite, left.Token);
            return null!;
        });

        var ask = () => Directory(identity, log).FindOwnerAsync(Key, left.Token);

        await ask.Should().ThrowAsync<OperationCanceledException>();
        log.Lines.Should().BeEmpty();
    }

    private static async Task ShouldBeUnavailableAsync(Identity identity, LogLines? log = null)
    {
        var ask = () => Directory(identity, log ?? new LogLines()).FindOwnerAsync(Key, CancellationToken.None);

        await ask.Should().ThrowAsync<UnavailableException>();
    }

    private static Task<ApiKeyOwner?> FindAsync(Identity identity) => Directory(identity, new LogLines()).FindOwnerAsync(Key, CancellationToken.None);

    private static IdentityKeyDirectory Directory(Identity identity, LogLines log) => new(
        identity,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["IdentityServiceInternalUrl"] = "http://identity.test",
            ["INTERNAL_API_KEY"] = "the-internal-key",
        }).Build(),
        log);

    private static Identity Answers(HttpStatusCode status, object body) =>
        new(_ => Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(body, options: JsonSerializerOptions.Web) }));

    private sealed class Identity(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            name.Should().Be(IdentityKeyDirectory.ClientName);
            return new HttpClient(this, disposeHandler: false);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request).WaitAsync(cancellationToken);
    }

    private sealed class LogLines : ILogger<IdentityKeyDirectory>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add($"{logLevel}: {formatter(state, exception)}{exception}");
    }
}
