using System.Text;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Common;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Webhooks;

/// <summary>
/// Applies a provider webhook to a payment at most once, and never backwards.
/// </summary>
/// <remarks>
/// <para>Order of operations:</para>
/// <list type="number">
/// <item>Verify the HMAC signature over the raw bytes, before parsing anything.</item>
/// <item>Open a transaction and insert the event id first. The unique index on EventId turns a
/// duplicate delivery, even a concurrent one, into a constraint violation, so the duplicate is detected
/// by the database rather than by a check-then-act race.</item>
/// <item>Load the payment and ask the state machine. Late (out-of-order) and repeated statuses are
/// recorded as ignored; only forward moves change the payment.</item>
/// <item>Commit the event row and the payment change together. If anything fails, both roll back and
/// the provider's retry starts clean.</item>
/// </list>
/// <para>If the submission worker updates the same payment concurrently, the optimistic-concurrency
/// token rejects one writer; this handler then retries the whole transaction from a fresh read.</para>
/// </remarks>
public sealed partial class ProcessWebhookHandler(
    ILedgerDbContext db,
    WebhookSignatureVerifier verifier,
    IValidator<ProviderWebhookEvent> validator,
    IDbExceptionClassifier dbErrors,
    TimeProvider clock,
    ILogger<ProcessWebhookHandler> logger)
{
    private const int MaxAttempts = 3;

    private readonly ILogger _logger = logger;

    public async Task<WebhookResult> HandleAsync(string? signatureHeader, byte[] body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        verifier.Verify(signatureHeader, body);

        var webhook = Parse(body);
        await validator.ValidateAndThrowAsync(webhook, cancellationToken);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ApplyAsync(webhook, body, cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                db.ChangeTracker.Clear();
                LogConcurrencyRetry(webhook.Id, attempt);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                db.ChangeTracker.Clear();
                throw new ConflictException(
                    "Concurrent update",
                    $"Payment {webhook.Data.PaymentId} kept changing while event {webhook.Id} was applied. Retry the delivery.",
                    ex);
            }
        }
    }

    private async Task<WebhookResult> ApplyAsync(ProviderWebhookEvent webhook, byte[] body, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNowMicroseconds();

        var record = new WebhookEvent
        {
            EventId = webhook.Id,
            Type = webhook.Type,
            PaymentId = webhook.Data.PaymentId,
            Payload = Encoding.UTF8.GetString(body),
            ReceivedAt = now,
            Outcome = WebhookOutcome.Received,
        };
        db.WebhookEvents.Add(record);

        try
        {
            // Claim the event id before touching the payment.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (dbErrors.IsUniqueViolation(ex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            LogDuplicate(webhook.Id);
            return new WebhookResult(webhook.Id, WebhookOutcome.Duplicate, PaymentStatus: null);
        }

        var payment = await db.Payments.FirstOrDefaultAsync(p => p.Id == webhook.Data.PaymentId, cancellationToken);
        if (payment is null)
        {
            // Roll back the claim so a redelivery can be processed once the payment exists.
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            throw new NotFoundException("Payment", webhook.Data.PaymentId);
        }

        if (!webhook.TryGetTargetStatus(out var target))
        {
            record.Outcome = WebhookOutcome.Unsupported;
        }
        else if (webhook.Data.ProviderReference is { } claimed
                 && payment.ProviderReference is { } known
                 && !string.Equals(claimed, known, StringComparison.Ordinal))
        {
            // The event names a different provider payment than the one on record: do not trust it.
            record.Outcome = WebhookOutcome.Conflict;
            LogReferenceMismatch(webhook.Id, payment.Id, known, claimed);
        }
        else
        {
            if (webhook.Data.ProviderReference is { } providerReference)
            {
                payment.AttachProviderReference(providerReference, now);
            }

            var decision = payment.TransitionTo(target, now);
            record.Outcome = decision switch
            {
                TransitionDecision.Advance => WebhookOutcome.Applied,
                TransitionDecision.Conflict => WebhookOutcome.Conflict,
                _ => WebhookOutcome.Ignored,
            };

            if (decision == TransitionDecision.Conflict)
            {
                LogConflict(webhook.Id, payment.Id, payment.Status, target);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        LogProcessed(webhook.Id, webhook.Type, payment.Id, record.Outcome, payment.Status);
        return new WebhookResult(webhook.Id, record.Outcome, payment.Status);
    }

    private static ProviderWebhookEvent Parse(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize<ProviderWebhookEvent>(body, LedgerJson.Options)
                ?? throw Invalid("The webhook body is empty.");
        }
        catch (JsonException ex)
        {
            throw Invalid($"The webhook body is not a valid event: {ex.Message}");
        }

        static ValidationException Invalid(string message) => new([new ValidationFailure("body", message)]);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Webhook {EventId} ({Type}) for payment {PaymentId}: {Outcome}; payment is {Status}")]
    private partial void LogProcessed(string eventId, string type, Guid paymentId, WebhookOutcome outcome, PaymentStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Webhook {EventId} was already processed; acknowledging the duplicate")]
    private partial void LogDuplicate(string eventId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Webhook {EventId} asks payment {PaymentId} to move from {Current} to {Target}, which contradicts its history; ignored")]
    private partial void LogConflict(string eventId, Guid paymentId, PaymentStatus current, PaymentStatus target);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Webhook {EventId} names provider payment {Claimed} but payment {PaymentId} is {Known}; ignored")]
    private partial void LogReferenceMismatch(string eventId, Guid paymentId, string known, string claimed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Webhook {EventId} hit a concurrent payment update (attempt {Attempt}); retrying")]
    private partial void LogConcurrencyRetry(string eventId, int attempt);
}
