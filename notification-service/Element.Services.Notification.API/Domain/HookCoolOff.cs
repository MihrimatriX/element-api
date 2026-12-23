using System.Collections.Concurrent;

namespace Element.Services.Notification.API.Domain;

/// <summary>
/// Remembers which hooks keep failing. After <see cref="FailuresBeforePause"/> failed deliveries in a row a hook is
/// paused for <see cref="Pause"/>, and after that one more failure pauses it again. One delivery that works clears it.
/// What a pause means is up to the fan-out: a broadcast leaves the hook out, a customer's event still tries it, but
/// only a few at a time. Each fan-out has its own memory, because a hook that refuses prices may well take orders.
/// Kept in memory only: a restart forgets it.
/// </summary>
public sealed class HookCoolOff(TimeProvider clock)
{
    /// <summary>Failed deliveries in a row before a hook is paused.</summary>
    public const int FailuresBeforePause = 3;

    /// <summary>How long a hook stays paused after its last failure.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);

    // ponytail: a hook that is deleted while it is failing keeps its entry until the restart (a few dozen bytes).
    private readonly ConcurrentDictionary<Guid, Failing> _failing = new();

    /// <summary>True while <paramref name="hookId"/> is paused. A hook without an id is never paused.</summary>
    public bool IsPaused(Guid hookId) =>
        _failing.TryGetValue(hookId, out var failing) && failing.PausedUntil > clock.GetUtcNow();

    /// <summary>A delivery to <paramref name="hookId"/> worked: forget its failures.</summary>
    public void Succeeded(Guid hookId) => _failing.TryRemove(hookId, out _);

    /// <summary>A delivery to <paramref name="hookId"/> failed: count it, and pause the hook once it failed often enough.</summary>
    public void Failed(Guid hookId)
    {
        if (hookId == Guid.Empty)
        {
            return;
        }

        _failing.AddOrUpdate(hookId, _ => After(1, default), (_, failing) => After(failing.Failures + 1, failing.PausedUntil));
    }

    private Failing After(int failures, DateTimeOffset pausedUntil) =>
        new(failures, failures >= FailuresBeforePause ? clock.GetUtcNow() + Pause : pausedUntil);

    private readonly record struct Failing(int Failures, DateTimeOffset PausedUntil);
}
