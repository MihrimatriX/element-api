using Element.Shared.Database;
using MassTransit;
using MassTransit.Middleware;

namespace Element.Shared.Messaging;

/// <summary>
/// What happens to a message whose retries are used up. When PostgreSQL was the problem, nothing is wrong with the
/// message: it goes back on its queue and is tried again until the database answers, however long that takes. Parked
/// in the _error queue, a paid order would wait for a person, a sale would be missing in the day's volume and the data
/// of a deleted account would stay. Everything else is parked there as usual. wallet-service draws the same line
/// (RabbitConfig.walletFailedRecoverer).
/// </summary>
public static class DatabaseOutageRequeue
{
    /// <summary>Lets the endpoint keep its messages while the database is unavailable. Its consumers must tolerate repeats.</summary>
    public static void KeepMessagesDuringDatabaseOutage(this IReceiveEndpointConfigurator endpoint) =>
        endpoint.ConfigureError(error =>
        {
            error.UseFilter(new RequeueFilter());
            // What MassTransit does when nothing is configured here.
            error.UseFilter(new GenerateFaultFilter());
            error.UseFilter(new ErrorTransportFilter());
        });

    private sealed class RequeueFilter : IFilter<ExceptionReceiveContext>
    {
        private readonly RethrowErrorTransportFilter _requeue = new(); // a delivery that ends in an exception is requeued

        public Task Send(ExceptionReceiveContext context, IPipe<ExceptionReceiveContext> next) =>
            DatabaseOutage.Caused(context.Exception) ? _requeue.Send(context, next) : next.Send(context);

        public void Probe(ProbeContext context) => context.CreateFilterScope("databaseOutage");
    }
}
