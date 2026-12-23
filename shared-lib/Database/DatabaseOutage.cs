using System.Diagnostics;
using System.Net.Sockets;
using Npgsql;

namespace Element.Shared.Database;

/// <summary>
/// Tells a database that is away from a request or a message that is wrong: the first passes by itself, the second does not.
/// </summary>
public static class DatabaseOutage
{
    /// <summary>True when a cause of <paramref name="failure"/> says that the database was unreachable or could not answer for now.</summary>
    public static bool Caused(Exception failure)
    {
        for (var cause = failure; cause is not null; cause = cause.InnerException)
        {
            if (cause is NpgsqlException { IsTransient: true } || (cause is SocketException or TimeoutException && IsFromNpgsql(cause)))
            {
                return true;
            }
        }

        return false;
    }

    // The name of a stopped container is gone. Npgsql passes on what the name lookup throws, or that it took too long,
    // without a word about the database, so only the place it comes from tells. Another service that is away looks the same.
    private static bool IsFromNpgsql(Exception failure) => new StackTrace(failure).GetFrames()
        .Any(frame => frame.GetMethod()?.DeclaringType?.Assembly == typeof(NpgsqlException).Assembly);
}
