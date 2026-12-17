using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Common;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Payments.Submission;

/// <summary>
/// Sends pending payments to the provider. One pass handles at most <see cref="SubmissionOptions.BatchSize"/> payments.
/// </summary>
/// <remarks>
/// <para>
/// This is the only place PayLedger calls the provider, and it runs outside any request and outside
/// any database transaction: a slow provider never holds a lock or a client connection open.
/// </para>
/// <para>
/// Each payment is its own unit of work. If a webhook moved the payment while the provider call was in
/// flight, the optimistic-concurrency check makes this save fail instead of overwriting the newer
/// state, and the payment is simply left to the webhook.
/// </para>
/// <para>
/// A failure whose outcome is unknown (timeout, 5xx, open circuit) never marks the payment failed: the
/// provider may have accepted it. The payment stays pending and is retried with the same idempotency
/// key, so the provider cannot charge twice.
/// </para>
/// </remarks>
public sealed partial class PaymentSubmissionProcessor(
    ILedgerDbContext db,
    IPaymentProviderClient provider,
    TimeProvider clock,
    IOptions<SubmissionOptions> options,
    ILogger<PaymentSubmissionProcessor> logger)
{
    private readonly SubmissionOptions _options = options.Value;
    private readonly ILogger _logger = logger;

    /// <summary>Submits the payments that are due. Returns how many were attempted.</summary>
    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNowMicroseconds();
        var dueIds = await db.Payments
            .AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Pending && p.NextSubmissionAt != null && p.NextSubmissionAt <= now)
            .OrderBy(p => p.NextSubmissionAt)
            .Select(p => p.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var id in dueIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await SubmitOneAsync(id, cancellationToken);
        }

        return dueIds.Count;
    }

    private async Task SubmitOneAsync(Guid paymentId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var payment = await db.Payments.FirstOrDefaultAsync(
            p => p.Id == paymentId && p.Status == PaymentStatus.Pending,
            cancellationToken);
        if (payment is null)
        {
            return; // A webhook already moved it on.
        }

        try
        {
            var result = await provider.SubmitAsync(
                new ProviderPaymentRequest(payment.Id, payment.Amount, payment.Currency, payment.Description),
                cancellationToken);

            var now = clock.GetUtcNowMicroseconds();
            payment.AttachProviderReference(result.ProviderReference, now);
            payment.MarkSubmitted(now);
            payment.TransitionTo(result.Status, now);
            LogSubmitted(payment.Id, result.ProviderReference, payment.Status);
        }
        catch (PaymentProviderException ex)
        {
            var now = clock.GetUtcNowMicroseconds();
            var attempt = payment.SubmissionAttempts + 1;
            DateTimeOffset? retryAt = attempt >= _options.MaxAttempts ? null : now + Backoff(attempt);
            payment.RecordSubmissionFailure(now, retryAt);

            if (retryAt is null)
            {
                LogGaveUp(ex, payment.Id, attempt);
            }
            else
            {
                LogRetryScheduled(ex, payment.Id, attempt, ex.IsTransient, retryAt.Value);
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            LogConcurrentUpdate(payment.Id);
        }
    }

    private TimeSpan Backoff(int attempt)
    {
        var exponent = Math.Min(attempt - 1, 16);
        var delay = TimeSpan.FromTicks(_options.RetryBaseDelay.Ticks * (1L << exponent));
        return delay < _options.RetryMaxDelay ? delay : _options.RetryMaxDelay;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Submitted payment {PaymentId} to the provider as {ProviderReference}; status {Status}")]
    private partial void LogSubmitted(Guid paymentId, string providerReference, PaymentStatus status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Submitting payment {PaymentId} failed (attempt {Attempt}, transient: {IsTransient}); retrying at {RetryAt}")]
    private partial void LogRetryScheduled(Exception exception, Guid paymentId, int attempt, bool isTransient, DateTimeOffset retryAt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Submitting payment {PaymentId} failed {Attempt} times; it stays pending and needs manual review")]
    private partial void LogGaveUp(Exception exception, Guid paymentId, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payment {PaymentId} changed while it was being submitted; leaving the newer state in place")]
    private partial void LogConcurrentUpdate(Guid paymentId);
}
