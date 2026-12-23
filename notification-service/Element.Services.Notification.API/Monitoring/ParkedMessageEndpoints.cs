namespace Element.Services.Notification.API.Monitoring;

/// <summary>
/// The two answers about parked messages. Both are 503 while a message is parked or the broker cannot be asked, so
/// an uptime monitor alerts on it. The detailed one names the queues and stays on the internal network; the gateway
/// routes only the summary.
/// </summary>
public static class ParkedMessageEndpoints
{
    /// <summary>Registers the monitor and its client: the RabbitMQ management API with the broker user this service already has.</summary>
    public static IServiceCollection AddParkedMessageMonitor(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(ParkedMessageMonitor.ClientName, client => ParkedMessageMonitor.ConfigureClient(client, configuration));
        return services.AddSingleton<ParkedMessageMonitor>();
    }

    public static void MapParkedMessageEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/health/parked", async (ParkedMessageMonitor monitor, CancellationToken ct) =>
        {
            var report = await monitor.ReadAsync(ct);
            return Answer(report, new
            {
                status = report.Status,
                parkedMessages = report.Total,
                checkedAt = report.CheckedAt,
                queues = report.Queues.Select(queue => new { name = queue.Name, messages = queue.Messages }),
            });
        }).WithTags("Ops");

        routes.MapGet("/api/v1/status/messages", async (ParkedMessageMonitor monitor, CancellationToken ct) =>
        {
            var report = await monitor.ReadAsync(ct);
            return Answer(report, new
            {
                status = report.Status,
                parkedMessages = report.Total,
                checkedAt = report.CheckedAt,
            });
        }).WithTags("Ops");
    }

    private static IResult Answer(ParkedMessageReport report, object body) =>
        Results.Json(body, statusCode: report.NothingParked ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
}
