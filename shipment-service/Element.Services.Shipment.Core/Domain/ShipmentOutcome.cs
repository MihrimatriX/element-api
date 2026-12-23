using System.Diagnostics;

namespace Element.Services.Shipment.Core.Domain;

/// <summary>
/// What the carrier decided about an order, and the only two things it can decide. A tracking number and a
/// dispatch time exist exactly when the order shipped, so no code can read them from a refused one.
/// </summary>
public abstract record ShipmentOutcome
{
    private ShipmentOutcome()
    {
    }

    /// <summary>The outcome in one word, as it is stored and as the API answers it.</summary>
    public abstract string Status { get; }

    /// <summary>Handles both outcomes. A third one would make every caller of this method fail to compile.</summary>
    public T Match<T>(Func<Shipped, T> shipped, Func<Failed, T> failed) => this switch
    {
        Shipped outcome => shipped(outcome),
        Failed outcome => failed(outcome),
        _ => throw new UnreachableException(),
    };

    /// <summary>The order left the warehouse.</summary>
    public sealed record Shipped(TrackingNumber TrackingNumber, DateTime DispatchedAt) : ShipmentOutcome
    {
        public const string Name = "Shipped";

        public override string Status => Name;
    }

    /// <summary>The carrier refused the order; <paramref name="Reason"/> is what the customer is told.</summary>
    public sealed record Failed(string Reason) : ShipmentOutcome
    {
        public const string Name = "Failed";

        /// <summary>The reason is told once and not stored; a repeated request gets this one.</summary>
        public static readonly Failed Earlier = new("Shipment previously failed");

        public override string Status => Name;
    }
}
