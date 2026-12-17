using System.Security.Cryptography;
using System.Text.Json;
using PayLedger.Application.Common;

namespace PayLedger.Application.Payments.CreatePayment;

/// <summary>
/// Fingerprints a create-payment request so a reused Idempotency-Key can be checked against the
/// payload it was first used with.
/// </summary>
/// <remarks>
/// The hash covers the canonical form of the parsed request, not the raw bytes: the same payment sent
/// with different whitespace or property order is the same request, while any change to a value that
/// affects money (amount, currency, description) is a different one.
/// </remarks>
public static class RequestHasher
{
    public static string Hash(CreatePaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var canonical = JsonSerializer.SerializeToUtf8Bytes(
            new CanonicalRequest(request.Amount, request.Currency, request.Description),
            LedgerJson.Options);
        return Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
    }

    // Declaration order fixes the property order of the canonical JSON.
    private sealed record CanonicalRequest(long Amount, string Currency, string? Description);
}
