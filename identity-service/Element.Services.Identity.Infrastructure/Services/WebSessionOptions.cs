using Element.Services.Identity.Core.Entities;

namespace Element.Services.Identity.Infrastructure.Services;

/// <summary>How long a web session lasts (configuration section <c>Session</c>).</summary>
public sealed class WebSessionOptions
{
    /// <summary>Days a session stays open without being renewed. A browser that comes back later signs in again.</summary>
    public double IdleDays { get; set; } = 14;

    /// <summary>Days after the sign-in at which the session ends however often it was renewed.</summary>
    public double LongestDays { get; set; } = 90;

    /// <summary>How often the job looks for ended sessions the gateway has not been told about.</summary>
    public TimeSpan EndedMarkRetryEvery { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The two lifetimes as the domain takes them; throws when one of them is not positive.</summary>
    public SessionLifetimes ToLifetimes() => new(TimeSpan.FromDays(IdleDays), TimeSpan.FromDays(LongestDays));
}
