namespace PayLedger.Application.Idempotency;

/// <summary>
/// One row per (merchant, Idempotency-Key). Written in the same database transaction as the payment
/// it created, so a key can never exist without its payment, or a payment without its key.
/// </summary>
public sealed class IdempotencyRecord
{
    public const int KeyMaxLength = 255;

    public long Id { get; set; }

    public required string MerchantId { get; init; }

    public required string Key { get; init; }

    /// <summary>Lower-case hex SHA-256 of the canonical request payload.</summary>
    public required string RequestHash { get; init; }

    /// <summary>The exact JSON body returned the first time, replayed for every retry.</summary>
    public required string ResponseBody { get; init; }

    public required Guid PaymentId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}
