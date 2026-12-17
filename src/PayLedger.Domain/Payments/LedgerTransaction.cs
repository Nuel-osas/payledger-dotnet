namespace PayLedger.Domain.Payments;

/// <summary>
/// An append-only ledger entry recording that a payment entered a status.
/// Entries are never updated or deleted.
/// </summary>
public sealed class LedgerTransaction
{
    // Used by EF Core when materialising rows.
    private LedgerTransaction()
    {
    }

    internal LedgerTransaction(Payment payment, TransactionType type, DateTimeOffset createdAt)
    {
        Payment = payment;
        PaymentId = payment.Id;
        MerchantId = payment.MerchantId;
        Type = type;
        Amount = payment.Amount;
        Currency = payment.Currency;
        CreatedAt = createdAt;
    }

    /// <summary>Database-assigned, strictly increasing within the table. Used as the pagination tie-breaker.</summary>
    public long Id { get; private set; }

    public Guid PaymentId { get; private set; }

    public Payment Payment { get; private set; } = null!;

    /// <summary>Copied from the payment so merchant-scoped queries never need a join.</summary>
    public string MerchantId { get; private set; } = null!;

    public TransactionType Type { get; private set; }

    /// <summary>The payment amount in the currency's minor unit (cents for USD).</summary>
    public long Amount { get; private set; }

    public string Currency { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }
}
