namespace PayLedger.Domain.Payments;

/// <summary>The kind of ledger entry. One entry is written for every status a payment enters.</summary>
public enum TransactionType
{
    /// <summary>The payment was created (status pending).</summary>
    Created = 0,

    /// <summary>The provider started processing the payment.</summary>
    Processing = 1,

    /// <summary>The payment succeeded and money was captured.</summary>
    Succeeded = 2,

    /// <summary>The payment failed.</summary>
    Failed = 3,

    /// <summary>The payment was refunded.</summary>
    Refunded = 4,
}
