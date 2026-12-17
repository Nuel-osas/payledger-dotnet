using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using PayLedger.Application.Common;

namespace PayLedger.Application.Webhooks;

/// <summary>
/// Verifies the <c>Provider-Signature</c> header: <c>t=&lt;unix seconds&gt;,v1=&lt;hex HMAC-SHA256&gt;</c>.
/// </summary>
/// <remarks>
/// <para>The signed message is <c>"{t}." + raw request body</c>, so the signature covers the exact bytes
/// received and the timestamp; neither can be changed without the secret.</para>
/// <para>The timestamp must be within <see cref="WebhookOptions.ToleranceSeconds"/> of now. That bounds
/// how long a captured request can be replayed; within the window, event-id de-duplication catches it.</para>
/// <para>Digests are compared with <see cref="CryptographicOperations.FixedTimeEquals"/>, so the time
/// taken does not reveal how many leading bytes matched. Several <c>v1</c> values are accepted so the
/// provider can sign with an old and a new secret while the secret is rotated.</para>
/// </remarks>
public sealed class WebhookSignatureVerifier(IOptions<WebhookOptions> options, TimeProvider clock)
{
    public const string HeaderName = "Provider-Signature";

    // Unix seconds for 9999-12-31; anything larger is not a real timestamp.
    private const long MaxUnixSeconds = 253_402_300_799;

    private readonly byte[] _secret = Encoding.UTF8.GetBytes(options.Value.Secret);
    private readonly long _toleranceSeconds = options.Value.ToleranceSeconds;

    /// <summary>Throws <see cref="WebhookVerificationException"/> unless the header is a valid, fresh signature of <paramref name="body"/>.</summary>
    public void Verify(string? signatureHeader, ReadOnlySpan<byte> body)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            throw new WebhookVerificationException($"The {HeaderName} header is missing.");
        }

        if (!TryParseHeader(signatureHeader, out var timestamp, out var signatures))
        {
            throw new WebhookVerificationException($"The {HeaderName} header is malformed.");
        }

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (Math.Abs(now - timestamp) > _toleranceSeconds)
        {
            throw new WebhookVerificationException("The signature timestamp is outside the allowed window.");
        }

        var expected = ComputeSignature(_secret, timestamp, body);
        foreach (var candidate in signatures)
        {
            if (CryptographicOperations.FixedTimeEquals(expected, candidate))
            {
                return;
            }
        }

        throw new WebhookVerificationException("The signature does not match the request body.");
    }

    /// <summary>HMAC-SHA256 over <c>"{timestamp}." + body</c>.</summary>
    public static byte[] ComputeSignature(ReadOnlySpan<byte> secret, long timestamp, ReadOnlySpan<byte> body)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, secret);
        hmac.AppendData(Encoding.ASCII.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "."));
        hmac.AppendData(body);
        return hmac.GetHashAndReset();
    }

    /// <summary>Builds a header value the way the provider does. Used by tests and the README's curl example.</summary>
    public static string CreateHeader(string secret, long timestamp, ReadOnlySpan<byte> body) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"t={timestamp},v1={Convert.ToHexString(ComputeSignature(Encoding.UTF8.GetBytes(secret), timestamp, body)).ToLowerInvariant()}");

    private static bool TryParseHeader(string header, out long timestamp, out List<byte[]> signatures)
    {
        timestamp = 0;
        signatures = [];
        var sawTimestamp = false;

        foreach (var part in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = part.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                return false;
            }

            var key = part[..separator];
            var value = part[(separator + 1)..];

            if (key == "t")
            {
                if (sawTimestamp
                    || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out timestamp)
                    || timestamp > MaxUnixSeconds)
                {
                    return false;
                }

                sawTimestamp = true;
            }
            else if (key == "v1")
            {
                // A value that is not 64 hex characters can never match; skip it rather than throw.
                if (value.Length == 64 && value.All(Uri.IsHexDigit))
                {
                    signatures.Add(Convert.FromHexString(value));
                }
            }

            // Unknown keys (future schemes such as v2) are ignored.
        }

        return sawTimestamp && signatures.Count > 0;
    }
}
