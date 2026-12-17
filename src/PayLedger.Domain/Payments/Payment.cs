using PayLedger.Domain.Common;

namespace PayLedger.Domain.Payments;

/// <summary>
/// A payment and the history of every status it has been in.
/// </summary>
/// <remarks>
/// Money is kept in integer minor units (cents) from the API to the database; nothing here uses
/// floating point. All state changes go through <see cref="TransitionTo"/>, which consults
/// <see cref="PaymentStatusMachine"/> and appends a <see cref="LedgerTransaction"/> for every move
/// that is applied. <see cref="Version"/> is an optimistic-concurrency token: two writers that read
/// the same version cannot both save.
/// </remarks>
public sealed class Payment
{
    public const int MerchantIdMaxLength = 64;
    public const int DescriptionMaxLength = 500;
    public const int ProviderReferenceMaxLength = 128;

    /// <summary>Upper bound for a single payment, in minor units (1,000,000,000.00).</summary>
    public const long MaxAmount = 100_000_000_000;

    private readonly List<LedgerTransaction> _transactions = [];

    // Used by EF Core when materialising rows.
    private Payment()
    {
    }

    public Guid Id { get; private set; }

    public string MerchantId { get; private set; } = null!;

    /// <summary>Amount in the currency's minor unit (cents for USD). Always positive.</summary>
    public long Amount { get; private set; }

    /// <summary>ISO 4217 currency code in upper case, for example USD.</summary>
    public string Currency { get; private set; } = null!;

    public string? Description { get; private set; }

    public PaymentStatus Status { get; private set; }

    /// <summary>The provider's own id for this payment, once known.</summary>
    public string? ProviderReference { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>How many times the submission worker has sent this payment to the provider.</summary>
    public int SubmissionAttempts { get; private set; }

    /// <summary>When the submission worker should next send this payment, or null when it should not.</summary>
    public DateTimeOffset? NextSubmissionAt { get; private set; }

    /// <summary>Optimistic-concurrency token, incremented on every change.</summary>
    public int Version { get; private set; }

    public IReadOnlyCollection<LedgerTransaction> Transactions => _transactions.AsReadOnly();

    public static Payment Create(
        Guid id,
        string merchantId,
        long amount,
        string currency,
        string? description,
        DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("A payment id is required.");
        }

        if (string.IsNullOrWhiteSpace(merchantId) || merchantId.Length > MerchantIdMaxLength)
        {
            throw new DomainException("A merchant id of at most 64 characters is required.");
        }

        if (amount is <= 0 or > MaxAmount)
        {
            throw new DomainException($"Amount must be between 1 and {MaxAmount} minor units.");
        }

        if (!IsCurrencyCode(currency))
        {
            throw new DomainException("Currency must be a three-letter ISO 4217 code in upper case.");
        }

        if (description is { Length: > DescriptionMaxLength })
        {
            throw new DomainException($"Description must be at most {DescriptionMaxLength} characters.");
        }

        var payment = new Payment
        {
            Id = id,
            MerchantId = merchantId,
            Amount = amount,
            Currency = currency,
            Description = description,
            Status = PaymentStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
            NextSubmissionAt = now,
        };
        payment._transactions.Add(new LedgerTransaction(payment, TransactionType.Created, now));
        return payment;
    }

    /// <summary>
    /// Moves the payment to <paramref name="target"/> if the state machine allows it.
    /// Late, repeated or contradictory requests leave the payment untouched.
    /// </summary>
    public TransitionDecision TransitionTo(PaymentStatus target, DateTimeOffset now)
    {
        var decision = PaymentStatusMachine.Decide(Status, target);
        if (decision != TransitionDecision.Advance)
        {
            return decision;
        }

        Status = target;
        NextSubmissionAt = null; // Only pending payments are submitted.
        _transactions.Add(new LedgerTransaction(this, ToTransactionType(target), now));
        Touch(now);
        return decision;
    }

    /// <summary>Records the provider's id for this payment. A different id for the same payment is a provider bug.</summary>
    public void AttachProviderReference(string providerReference, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(providerReference) || providerReference.Length > ProviderReferenceMaxLength)
        {
            throw new DomainException("A provider reference of at most 128 characters is required.");
        }

        if (ProviderReference == providerReference)
        {
            return;
        }

        if (ProviderReference is not null)
        {
            throw new DomainException(
                $"Payment {Id} already has provider reference '{ProviderReference}', not '{providerReference}'.");
        }

        ProviderReference = providerReference;
        Touch(now);
    }

    /// <summary>The provider acknowledged the submission. Stop resubmitting.</summary>
    public void MarkSubmitted(DateTimeOffset now)
    {
        SubmissionAttempts++;
        NextSubmissionAt = null;
        Touch(now);
    }

    /// <summary>
    /// The submission failed or its outcome is unknown. The payment stays pending (never failed:
    /// the provider may have received it) and is retried at <paramref name="retryAt"/>, or not at all
    /// when <paramref name="retryAt"/> is null.
    /// </summary>
    public void RecordSubmissionFailure(DateTimeOffset now, DateTimeOffset? retryAt)
    {
        SubmissionAttempts++;
        NextSubmissionAt = Status == PaymentStatus.Pending ? retryAt : null;
        Touch(now);
    }

    private static TransactionType ToTransactionType(PaymentStatus status) => status switch
    {
        PaymentStatus.Pending => TransactionType.Created,
        PaymentStatus.Processing => TransactionType.Processing,
        PaymentStatus.Succeeded => TransactionType.Succeeded,
        PaymentStatus.Failed => TransactionType.Failed,
        PaymentStatus.Refunded => TransactionType.Refunded,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown payment status."),
    };

    private static bool IsCurrencyCode(string? value) =>
        value is { Length: 3 } && value.All(c => c is >= 'A' and <= 'Z');

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version++;
    }
}
