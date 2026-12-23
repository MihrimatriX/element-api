using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Element.Services.Notification.API.Monitoring;

/// <summary>A queue where messages wait after every retry failed, and how many wait there now.</summary>
public sealed record ParkedQueue(string Name, long Messages);

/// <summary>What the broker said on the last check. <see cref="BrokerReachable"/> is false when it could not be asked.</summary>
public sealed record ParkedMessageReport(bool BrokerReachable, IReadOnlyList<ParkedQueue> Queues, DateTimeOffset CheckedAt)
{
    public long Total => Queues.Sum(queue => queue.Messages);

    /// <summary>True only when the broker said so: no answer is no good news.</summary>
    public bool NothingParked => BrokerReachable && Total == 0;

    /// <summary>"ok" with nothing parked, "parked" with at least one message waiting, "unknown" without an answer.</summary>
    public string Status => NothingParked ? "ok" : BrokerReachable ? "parked" : "unknown";
}

/// <summary>
/// Counts the messages parked in the broker's dead-end queues: <c>*_failed</c> (wallet, inventory and order
/// park a message there after their retries), <c>*_error</c> (MassTransit's equivalent) and <c>*_skipped</c>
/// (MassTransit: a message no consumer took). Nothing else watches these queues, so a parked refund would
/// otherwise stay unnoticed until a customer complains (finding 14).
/// <para>
/// The numbers come from the RabbitMQ management API in one call. The answer is kept for
/// <see cref="CacheLifetime"/>, so a public probe that is called often still costs the broker one request.
/// </para>
/// </summary>
public sealed class ParkedMessageMonitor
{
    public const string ClientName = "rabbitmq-management";
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);

    private const int DefaultManagementPort = 15672;
    private const string DefaultCredential = "guest";
    private static readonly string[] ParkingSuffixes = ["_failed", "_error", "_skipped"];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _time;
    private readonly ILogger<ParkedMessageMonitor> _logger;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private ParkedMessageReport? _last;

    public ParkedMessageMonitor(IHttpClientFactory httpClientFactory, TimeProvider time, ILogger<ParkedMessageMonitor> logger)
    {
        _httpClientFactory = httpClientFactory;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Points the named client at the management API: <c>RabbitMQ:ManagementUrl</c>, or the AMQP host on port
    /// 15672, with the same user the service already connects to the broker with.
    /// </summary>
    public static void ConfigureClient(HttpClient client, IConfiguration configuration)
    {
        var baseUrl = configuration["RabbitMQ:ManagementUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
            baseUrl = $"http://{configuration["RabbitMQ:Host"] ?? "localhost"}:{DefaultManagementPort}";

        client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        client.Timeout = RequestTimeout;

        var username = configuration["RabbitMQ:Username"] ?? DefaultCredential;
        var password = configuration["RabbitMQ:Password"] ?? DefaultCredential;
        var credential = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credential);
    }

    /// <summary>Returns the last answer while it is fresh, otherwise asks the broker once.</summary>
    public async Task<ParkedMessageReport> ReadAsync(CancellationToken cancellationToken)
    {
        if (IsFresh(_last))
            return _last!;

        await _refresh.WaitAsync(cancellationToken);
        try
        {
            // Another request may have refreshed it while this one waited.
            if (IsFresh(_last))
                return _last!;

            _last = await AskBrokerAsync(cancellationToken);
            return _last;
        }
        finally
        {
            _refresh.Release();
        }
    }

    /// <summary>True for a queue name that ends in one of the parking suffixes.</summary>
    public static bool IsParkingQueue(string name) =>
        ParkingSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.Ordinal));

    /// <summary>Keeps the parking queues of the broker's list, sorted by name.</summary>
    public static IReadOnlyList<ParkedQueue> SelectParkingQueues(IEnumerable<ParkedQueue> queues) =>
        queues.Where(queue => IsParkingQueue(queue.Name))
            .OrderBy(queue => queue.Name, StringComparer.Ordinal)
            .ToList();

    private bool IsFresh(ParkedMessageReport? report) =>
        report is not null && _time.GetUtcNow() - report.CheckedAt < CacheLifetime;

    private async Task<ParkedMessageReport> AskBrokerAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        try
        {
            var client = _httpClientFactory.CreateClient(ClientName);
            using var response = await client.GetAsync("api/queues?columns=name,messages", cancellationToken);
            response.EnsureSuccessStatusCode();

            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            var rows = await JsonSerializer.DeserializeAsync<List<QueueRow>>(body, cancellationToken: cancellationToken) ?? [];
            var parked = SelectParkingQueues(rows.Select(row => new ParkedQueue(row.Name ?? string.Empty, row.Messages ?? 0)));

            var total = parked.Sum(queue => queue.Messages);
            if (total > 0)
            {
                _logger.LogWarning("{Count} message(s) parked: {Queues}", total,
                    string.Join(", ", parked.Where(queue => queue.Messages > 0).Select(queue => $"{queue.Name}={queue.Messages}")));
            }

            return new ParkedMessageReport(true, parked, now);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;

            _logger.LogWarning(ex, "Could not read queue depths from the RabbitMQ management API");
            return new ParkedMessageReport(false, [], now);
        }
    }

    // A queue that is starting or has no leader answers without "messages"; count that as nothing waiting.
    private sealed record QueueRow(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("messages")] long? Messages);
}
