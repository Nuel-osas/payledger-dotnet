using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PayLedger.Application.Common;
using PayLedger.Application.Webhooks;

namespace PayLedger.UnitTests.Application;

public sealed class WebhookSignatureVerifierTests
{
    private const string Secret = "unit-test-webhook-secret-0123456789abcdef";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"id":"evt_1","type":"payment.succeeded"}""");

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly WebhookSignatureVerifier _verifier;

    public WebhookSignatureVerifierTests() =>
        _verifier = new WebhookSignatureVerifier(Options.Create(new WebhookOptions { Secret = Secret, ToleranceSeconds = 300 }), _clock);

    private long Now => _clock.GetUtcNow().ToUnixTimeSeconds();

    [Fact]
    public void A_fresh_valid_signature_passes() =>
        _verifier.Verify(WebhookSignatureVerifier.CreateHeader(Secret, Now, Body), Body);

    [Fact]
    public void The_signature_matches_an_independent_hmac_of_timestamp_dot_body()
    {
        // Same construction as: printf '%s' "$t.$body" | openssl dgst -sha256 -hmac "$secret"
        var expected = Convert.ToHexString(
                System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"{Now}.{Encoding.UTF8.GetString(Body)}")))
            .ToLowerInvariant();

        Assert.Equal($"t={Now},v1={expected}", WebhookSignatureVerifier.CreateHeader(Secret, Now, Body));
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void A_timestamp_outside_the_window_fails_even_with_a_valid_signature(int offsetSeconds)
    {
        var header = WebhookSignatureVerifier.CreateHeader(Secret, Now + offsetSeconds, Body);

        var error = Assert.Throws<WebhookVerificationException>(() => _verifier.Verify(header, Body));
        Assert.Contains("window", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_changed_body_fails()
    {
        var header = WebhookSignatureVerifier.CreateHeader(Secret, Now, Body);
        var changed = Encoding.UTF8.GetBytes("""{"id":"evt_1","type":"payment.refunded"}""");

        Assert.Throws<WebhookVerificationException>(() => _verifier.Verify(header, changed));
    }

    [Fact]
    public void A_signature_from_another_secret_fails() =>
        Assert.Throws<WebhookVerificationException>(() =>
            _verifier.Verify(WebhookSignatureVerifier.CreateHeader("another-secret-that-is-long-enough-0000", Now, Body), Body));

    [Fact]
    public void Any_matching_v1_passes_so_secrets_can_be_rotated()
    {
        var old = WebhookSignatureVerifier.CreateHeader("previous-secret-that-is-long-enough-000", Now, Body);
        var current = WebhookSignatureVerifier.CreateHeader(Secret, Now, Body);
        var header = $"{old},{current.Split(',')[1]}";

        _verifier.Verify(header, Body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v1=abc")]
    [InlineData("t=notanumber,v1=00")]
    [InlineData("t=-1,v1=00")]
    [InlineData("t=99999999999999999999,v1=00")]
    [InlineData("t=1764590400")]
    [InlineData("garbage")]
    public void Missing_or_malformed_headers_fail_without_throwing_anything_else(string? header) =>
        Assert.Throws<WebhookVerificationException>(() => _verifier.Verify(header, Body));
}
