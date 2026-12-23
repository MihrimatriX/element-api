using System.Net.Sockets;
using Element.Shared.Database;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Element.Services.UnitTests.Shared;

/// <summary>
/// Which failures mean that the database is away: they keep a message on its queue and answer a request with 503.
/// What the broker then does is tested on RabbitMQ.
/// </summary>
public class DatabaseOutageTests
{
    private static readonly Exception Refused = new NpgsqlException("Failed to connect", new SocketException((int)SocketError.ConnectionRefused));

    public static TheoryData<string, Exception, bool> Failures => new()
    {
        { "refused", Refused, true },
        { "refused, as EF Core reports a query", new InvalidOperationException("likely due to a transient failure", Refused), true },
        { "refused, as EF Core reports a write", new DbUpdateException("see the inner exception", Refused), true },
        { "broken off", new NpgsqlException("Exception while reading from stream", new EndOfStreamException()), true },
        { "no answer", new NpgsqlException("Exception while reading from stream", new TimeoutException()), true },
        { "no free connection", new NpgsqlException("The connection pool has been exhausted", new TimeoutException()), true },
        { "shut down by the administrator", Postgres(PostgresErrorCodes.AdminShutdown), true },
        { "still starting", Postgres(PostgresErrorCodes.CannotConnectNow), true },
        { "a second shipment for the order", new DbUpdateException("see the inner exception", Postgres(PostgresErrorCodes.UniqueViolation)), false },
        { "a price the database refuses", new DbUpdateException("see the inner exception", Postgres(PostgresErrorCodes.CheckViolation)), false },
        { "a table that is not there", Postgres(PostgresErrorCodes.UndefinedTable), false },
        { "a request that is no order", new ArgumentException("A shipment needs an owner."), false },
        { "a stock level below zero", new ArgumentOutOfRangeException("stockGrams"), false },
        { "something slow that is not the database", new TimeoutException(), false },
        { "another service that is away", new HttpRequestException("Connection refused", new SocketException((int)SocketError.ConnectionRefused)), false },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void OnlyADatabaseThatIsAway_IsAnOutage(string what, Exception failure, bool expected) =>
        Assert.True(expected == DatabaseOutage.Caused(failure), what);

    /// <summary>A stopped container has no name any more, and Npgsql passes on what the name lookup throws as it is.</summary>
    [Fact]
    public async Task ADatabaseWhoseNameIsGone_IsAnOutage()
    {
        await using var connection = new NpgsqlConnection("Host=no-such-database.invalid;Timeout=5");

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => connection.OpenAsync());

        Assert.True(DatabaseOutage.Caused(failure), failure.ToString());
    }

    private static PostgresException Postgres(string sqlState) => new("message", "FATAL", "FATAL", sqlState);
}
