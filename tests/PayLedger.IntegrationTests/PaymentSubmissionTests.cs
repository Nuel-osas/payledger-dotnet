using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Payments.Submission;
using PayLedger.Domain.Payments;
using PayLedger.Infrastructure.Persistence;
using PayLedger.IntegrationTests.Infrastructure;

namespace PayLedger.IntegrationTests;

public sealed class PaymentSubmissionTests : ApiTestBase
{
    [Fact]
    public async Task A_pending_payment_is_submitted_once_and_moves_to_processing()
    {
        var payment = await CreatePaymentAsync();

        Assert.Equal(1, await RunProcessorAsync());
        Assert.Equal(0, await RunProcessorAsync()); // No longer due.

        var request = Assert.Single(Factory.Provider.Requests);
        Assert.Equal(payment.Id, request.PaymentId);
        Assert.Equal(1999, request.Amount);

        var stored = await Factory.WithDbAsync(db => db.Payments.AsNoTracking().SingleAsync());
        Assert.Equal(PaymentStatus.Processing, stored.Status);
        Assert.Equal($"prov_{payment.Id:N}", stored.ProviderReference);
        Assert.Null(stored.NextSubmissionAt);
    }

    [Fact]
    public async Task A_failed_submission_leaves_the_payment_pending_and_schedules_a_retry()
    {
        await CreatePaymentAsync();
        Factory.Provider.Respond = _ => throw new PaymentProviderException("timeout", isTransient: true);

        await RunProcessorAsync();

        var stored = await Factory.WithDbAsync(db => db.Payments.AsNoTracking().SingleAsync());
        Assert.Equal(PaymentStatus.Pending, stored.Status); // Unknown outcome: never "failed".
        Assert.Equal(1, stored.SubmissionAttempts);
        Assert.Equal(Factory.Clock.GetUtcNow().AddSeconds(5), stored.NextSubmissionAt);

        // Not due yet; then due after the backoff, and the second attempt succeeds.
        Factory.Provider.Respond = r => new ProviderPaymentResult($"prov_{r.PaymentId:N}", PaymentStatus.Processing);
        Assert.Equal(0, await RunProcessorAsync());
        Factory.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, await RunProcessorAsync());
        Assert.Equal(PaymentStatus.Processing, (await Factory.WithDbAsync(db => db.Payments.AsNoTracking().SingleAsync())).Status);
    }

    [Fact]
    public async Task A_webhook_that_already_moved_the_payment_wins_over_a_late_submission()
    {
        var payment = await CreatePaymentAsync();
        using var webhook = await SendWebhookAsync("evt_early", "payment.succeeded", payment.Id);

        Assert.Equal(0, await RunProcessorAsync()); // No longer pending, so never submitted.
        Assert.Empty(Factory.Provider.Requests);
    }

    [Fact]
    public async Task Two_writers_holding_the_same_version_cannot_both_save()
    {
        // The worker and a webhook racing on one payment: whoever saves second must not overwrite the first.
        var payment = await CreatePaymentAsync();
        await using var scopeA = Factory.Services.CreateAsyncScope();
        await using var scopeB = Factory.Services.CreateAsyncScope();
        var writerA = scopeA.ServiceProvider.GetRequiredService<LedgerDbContext>();
        var writerB = scopeB.ServiceProvider.GetRequiredService<LedgerDbContext>();
        var seenByA = await writerA.Payments.SingleAsync(p => p.Id == payment.Id);
        var seenByB = await writerB.Payments.SingleAsync(p => p.Id == payment.Id);

        seenByA.TransitionTo(PaymentStatus.Succeeded, Factory.Clock.GetUtcNow());
        await writerA.SaveChangesAsync();

        seenByB.TransitionTo(PaymentStatus.Failed, Factory.Clock.GetUtcNow());
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => writerB.SaveChangesAsync());

        var stored = await Factory.WithDbAsync(db => db.Payments.AsNoTracking().SingleAsync());
        Assert.Equal(PaymentStatus.Succeeded, stored.Status);
        Assert.Equal(2, await Factory.WithDbAsync(db => db.Transactions.CountAsync()));
    }

    private async Task<int> RunProcessorAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PaymentSubmissionProcessor>().ProcessDueAsync(CancellationToken.None);
    }
}
