using PayLedger.Domain.Common;
using PayLedger.Domain.Payments;

namespace PayLedger.UnitTests.Domain;

public sealed class PaymentTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_starts_pending_with_one_created_entry_and_is_due_for_submission()
    {
        var payment = NewPayment();

        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(T0, payment.NextSubmissionAt);
        var entry = Assert.Single(payment.Transactions);
        Assert.Equal(TransactionType.Created, entry.Type);
        Assert.Equal(1999, entry.Amount);
        Assert.Equal("merchant_acme", entry.MerchantId);
    }

    [Fact]
    public void An_applied_transition_appends_an_entry_and_bumps_the_version()
    {
        var payment = NewPayment();

        var decision = payment.TransitionTo(PaymentStatus.Succeeded, T0.AddSeconds(1));

        Assert.Equal(TransitionDecision.Advance, decision);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal(1, payment.Version);
        Assert.Null(payment.NextSubmissionAt);
        Assert.Equal([TransactionType.Created, TransactionType.Succeeded], payment.Transactions.Select(t => t.Type));
    }

    [Fact]
    public void A_stale_transition_changes_nothing()
    {
        var payment = NewPayment();
        payment.TransitionTo(PaymentStatus.Succeeded, T0);

        var decision = payment.TransitionTo(PaymentStatus.Processing, T0.AddSeconds(1));

        Assert.Equal(TransitionDecision.Stale, decision);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal(1, payment.Version);
        Assert.Equal(2, payment.Transactions.Count);
    }

    [Theory]
    [InlineData(0, "USD")]
    [InlineData(-5, "USD")]
    [InlineData(Payment.MaxAmount + 1, "USD")]
    [InlineData(100, "usd")]
    [InlineData(100, "US")]
    public void Invalid_money_is_rejected(long amount, string currency) =>
        Assert.Throws<DomainException>(() => Payment.Create(Guid.NewGuid(), "merchant_acme", amount, currency, null, T0));

    [Fact]
    public void A_second_different_provider_reference_is_rejected()
    {
        var payment = NewPayment();
        payment.AttachProviderReference("prov_1", T0);
        payment.AttachProviderReference("prov_1", T0); // Same value: no-op.

        Assert.Throws<DomainException>(() => payment.AttachProviderReference("prov_2", T0));
    }

    [Fact]
    public void A_failed_submission_keeps_the_payment_pending()
    {
        var payment = NewPayment();

        payment.RecordSubmissionFailure(T0, T0.AddSeconds(5));

        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(1, payment.SubmissionAttempts);
        Assert.Equal(T0.AddSeconds(5), payment.NextSubmissionAt);
    }

    private static Payment NewPayment() => Payment.Create(Guid.NewGuid(), "merchant_acme", 1999, "USD", "Order #1042", T0);
}
