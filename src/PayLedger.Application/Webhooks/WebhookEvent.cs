namespace PayLedger.Application.Webhooks;

/// <summary>
/// One row per provider event id. The unique index on <see cref="EventId"/> is what makes webhook
/// processing at-most-once even though the provider delivers at-least-once.
/// </summary>
public sealed class WebhookEvent
{
    public const int EventIdMaxLength = 255;
    public const int TypeMaxLength = 100;

    public long Id { get; set; }

    public required string EventId { get; init; }

    public required string Type { get; init; }

    public Guid PaymentId { get; init; }

    public WebhookOutcome Outcome { get; set; }

    /// <summary>The verified raw body, kept for audit and replay.</summary>
    public required string Payload { get; init; }

    public required DateTimeOffset ReceivedAt { get; init; }
}

/// <summary>What processing a webhook did.</summary>
public enum WebhookOutcome
{
    /// <summary>Recorded, not yet decided. Never committed: the row is updated in the same transaction.</summary>
    Received = 0,

    /// <summary>The payment moved forward.</summary>
    Applied = 1,

    /// <summary>The event id was processed before. Nothing changed.</summary>
    Duplicate = 2,

    /// <summary>A late or repeated status (the payment is already there or past it). Nothing changed.</summary>
    Ignored = 3,

    /// <summary>The status contradicts the payment's branch, for example succeeded after failed. Nothing changed; logged as a warning.</summary>
    Conflict = 4,

    /// <summary>An event type PayLedger does not act on. Recorded and acknowledged.</summary>
    Unsupported = 5,
}
