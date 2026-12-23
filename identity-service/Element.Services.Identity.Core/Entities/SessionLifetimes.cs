namespace Element.Services.Identity.Core.Entities;

/// <summary>How long a web session lasts (ADR 0009).</summary>
public sealed record SessionLifetimes
{
    /// <summary>Throws when a lifetime is not positive: such a session would be over before it is used.</summary>
    public SessionLifetimes(TimeSpan idle, TimeSpan longest)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idle, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(longest, TimeSpan.Zero);
        Idle = idle;
        Longest = longest;
    }

    /// <summary>A session that is not renewed for this long is over.</summary>
    public TimeSpan Idle { get; }

    /// <summary>However often it is renewed, a session ends this long after the sign-in.</summary>
    public TimeSpan Longest { get; }
}
