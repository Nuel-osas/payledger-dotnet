using System.Linq.Expressions;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Payments;

/// <summary>A payment as returned by the API.</summary>
public sealed record PaymentResponse
{
    /// <summary>PayLedger's id for the payment.</summary>
    public required Guid Id { get; init; }

    /// <summary>Amount in the currency's minor unit (cents for USD).</summary>
    /// <example>1999</example>
    public required long Amount { get; init; }

    /// <summary>ISO 4217 currency code.</summary>
    /// <example>USD</example>
    public required string Currency { get; init; }

    /// <summary>Free text supplied by the merchant.</summary>
    /// <example>Order #1042</example>
    public string? Description { get; init; }

    /// <summary>Current status: pending, processing, succeeded, failed or refunded.</summary>
    public required PaymentStatus Status { get; init; }

    /// <summary>The provider's id for the payment, once the provider has accepted it.</summary>
    public string? ProviderReference { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Projection used by read queries, so EF Core selects only these columns.</summary>
    public static Expression<Func<Payment, PaymentResponse>> Projection { get; } = p => new PaymentResponse
    {
        Id = p.Id,
        Amount = p.Amount,
        Currency = p.Currency,
        Description = p.Description,
        Status = p.Status,
        ProviderReference = p.ProviderReference,
        CreatedAt = p.CreatedAt,
        UpdatedAt = p.UpdatedAt,
    };

    public static PaymentResponse From(Payment payment)
    {
        ArgumentNullException.ThrowIfNull(payment);
        return new PaymentResponse
        {
            Id = payment.Id,
            Amount = payment.Amount,
            Currency = payment.Currency,
            Description = payment.Description,
            Status = payment.Status,
            ProviderReference = payment.ProviderReference,
            CreatedAt = payment.CreatedAt,
            UpdatedAt = payment.UpdatedAt,
        };
    }
}
