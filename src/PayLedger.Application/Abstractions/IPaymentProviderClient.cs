using PayLedger.Domain.Payments;

namespace PayLedger.Application.Abstractions;

/// <summary>The outbound client for the upstream payment provider.</summary>
public interface IPaymentProviderClient
{
    /// <summary>
    /// Sends a payment to the provider. Safe to call more than once for the same payment:
    /// the payment id travels as the provider's idempotency key.
    /// </summary>
    /// <exception cref="PaymentProviderException">The provider rejected the call or could not be reached.</exception>
    Task<ProviderPaymentResult> SubmitAsync(ProviderPaymentRequest request, CancellationToken cancellationToken);
}

public sealed record ProviderPaymentRequest(Guid PaymentId, long Amount, string Currency, string? Description);

public sealed record ProviderPaymentResult(string ProviderReference, PaymentStatus Status);

/// <summary>
/// The provider call failed. <see cref="IsTransient"/> is true when the outcome is unknown or worth
/// retrying (timeouts, 5xx, an open circuit), false when the provider answered with a definite rejection.
/// </summary>
public sealed class PaymentProviderException(string message, bool isTransient, Exception? innerException = null)
    : Exception(message, innerException)
{
    public bool IsTransient { get; } = isTransient;
}
