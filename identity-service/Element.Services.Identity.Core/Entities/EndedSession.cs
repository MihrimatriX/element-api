namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// The fact that a web session ended before its access token ran out, kept until the gateway's Redis has taken
/// its mark once. It is written by the transaction that ends the session, so neither a Redis that is away nor a
/// crash of this service right after the commit can lose the mark: the job that finds this row writes it. What
/// Redis has taken and then loses itself (its last second, when it crashes) is not written again.
/// </summary>
public class EndedSession
{
    // EF Core materialises rows through this constructor.
    private EndedSession()
    {
    }

    public Guid SessionId { get; private set; }

    public DateTime EndedAt { get; private set; }

    public static EndedSession At(Guid sessionId, DateTime endedAt) => new() { SessionId = sessionId, EndedAt = endedAt };

    /// <summary>
    /// True while an access token of the session can still pass the gateway's own checks. After
    /// <paramref name="markLifetime"/> every such token is refused for its age and no mark is needed.
    /// </summary>
    public bool NeedsMark(DateTime now, TimeSpan markLifetime) => now < EndedAt + markLifetime;
}
