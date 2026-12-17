namespace PayLedger.Domain.Payments;

/// <summary>
/// Lifecycle of a payment. A payment only ever moves forward through these states;
/// see <see cref="PaymentStatusMachine"/> for the allowed moves.
/// </summary>
public enum PaymentStatus
{
    /// <summary>Accepted by PayLedger, not yet confirmed by the provider.</summary>
    Pending = 0,

    /// <summary>The provider accepted the payment and is processing it.</summary>
    Processing = 1,

    /// <summary>Money was captured. Terminal unless refunded.</summary>
    Succeeded = 2,

    /// <summary>The provider declined or the payment failed. Terminal.</summary>
    Failed = 3,

    /// <summary>A succeeded payment was refunded in full. Terminal.</summary>
    Refunded = 4,
}
