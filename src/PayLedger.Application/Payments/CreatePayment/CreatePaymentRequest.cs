namespace PayLedger.Application.Payments.CreatePayment;

/// <summary>Body of POST /api/v1/payments.</summary>
public sealed record CreatePaymentRequest
{
    /// <summary>Amount in the currency's minor unit (cents for USD). Must be positive.</summary>
    /// <example>1999</example>
    public long Amount { get; init; }

    /// <summary>ISO 4217 currency code in upper case.</summary>
    /// <example>USD</example>
    public string Currency { get; init; } = string.Empty;

    /// <summary>Optional free text, at most 500 characters.</summary>
    /// <example>Order #1042</example>
    public string? Description { get; init; }
}

/// <summary>A create-payment request together with who sent it and the key it was sent under.</summary>
public sealed record CreatePaymentCommand(string MerchantId, string IdempotencyKey, CreatePaymentRequest Request);

/// <summary>The payment, and whether this response is a replay of an earlier request with the same key.</summary>
public sealed record CreatePaymentResult(PaymentResponse Payment, bool Replayed);
