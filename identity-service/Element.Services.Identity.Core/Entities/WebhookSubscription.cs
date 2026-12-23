namespace Element.Services.Identity.Core.Entities;

/// <summary>
/// An HTTPS endpoint a user registered to receive events. Deleting it removes the row (and its secret).
/// Built only through <see cref="Create"/>, so a stored subscription always has an acceptable URL, a secret and
/// at least one supported event.
/// </summary>
public class WebhookSubscription
{
    /// <summary>Every hook costs a delivery attempt per event; an account may hold at most this many active ones.</summary>
    public const int MaxActivePerUser = 10;

    // EF Core materialises rows through this constructor.
    private WebhookSubscription()
    {
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Url { get; private set; } = string.Empty;

    /// <summary>Shared secret the notification service uses to sign deliveries.</summary>
    public string Secret { get; private set; } = string.Empty;

    /// <summary>Comma-separated event names, e.g. "price.updated,order.updated"; the form notification-service reads.</summary>
    public string Events { get; private set; } = string.Empty;

    public DateTime CreatedAt { get; private set; }
    public bool IsActive { get; private set; } = true;

    /// <summary><see cref="Events"/> as single names.</summary>
    public string[] EventNames => WebhookEvents.Split(Events);

    /// <summary>True while the account is below <see cref="MaxActivePerUser"/> active subscriptions.</summary>
    public static bool CanAddAnother(int activeCount) => activeCount < MaxActivePerUser;

    /// <summary>Creates an active subscription; a blank secret is a mistake of the caller and throws.</summary>
    public static WebhookSubscription Create(Guid userId, WebhookUrl url, string secret, WebhookEvents events, DateTime createdAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        return new WebhookSubscription
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Url = url.Value,
            Secret = secret,
            Events = events.ToString(),
            CreatedAt = createdAt,
            IsActive = true,
        };
    }
}
