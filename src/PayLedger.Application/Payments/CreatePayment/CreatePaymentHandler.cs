using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Common;
using PayLedger.Application.Idempotency;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Payments.CreatePayment;

/// <summary>
/// Creates a payment exactly once per (merchant, Idempotency-Key).
/// </summary>
/// <remarks>
/// The payment, its first ledger entry and the idempotency record (with the response snapshot) are
/// written by one SaveChanges, which is one database transaction. The unique index on
/// (MerchantId, Key) is the arbiter: when two requests with the same key race, the database lets
/// exactly one insert win, and the loser replays the winner's stored response. There is no
/// "in progress" state to expire, because nothing outside the transaction happens on this path:
/// the provider call is made later by the submission worker.
/// </remarks>
public sealed partial class CreatePaymentHandler(
    ILedgerDbContext db,
    IValidator<CreatePaymentCommand> validator,
    IDbExceptionClassifier dbErrors,
    TimeProvider clock,
    ILogger<CreatePaymentHandler> logger)
{
    // The .NET 8 logging source generator needs a field; it cannot see primary-constructor parameters.
    private readonly ILogger _logger = logger;

    public async Task<CreatePaymentResult> HandleAsync(CreatePaymentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var requestHash = RequestHasher.Hash(command.Request);

        var existing = await FindRecordAsync(command.MerchantId, command.IdempotencyKey, cancellationToken);
        if (existing is not null)
        {
            return Replay(existing, requestHash);
        }

        var now = clock.GetUtcNowMicroseconds();
        var payment = Payment.Create(
            Guid.NewGuid(),
            command.MerchantId,
            command.Request.Amount,
            command.Request.Currency,
            command.Request.Description,
            now);
        var response = PaymentResponse.From(payment);

        db.Payments.Add(payment);
        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            MerchantId = command.MerchantId,
            Key = command.IdempotencyKey,
            RequestHash = requestHash,
            ResponseBody = JsonSerializer.Serialize(response, LedgerJson.Options),
            PaymentId = payment.Id,
            CreatedAt = now,
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (dbErrors.IsUniqueViolation(ex))
        {
            // A concurrent request with the same key committed first. Nothing of ours was written.
            db.ChangeTracker.Clear();
            LogLostRace(command.MerchantId, command.IdempotencyKey);
            var winner = await FindRecordAsync(command.MerchantId, command.IdempotencyKey, cancellationToken)
                ?? throw new InvalidOperationException("Unique violation on an idempotency key that cannot be read back.", ex);
            return Replay(winner, requestHash);
        }

        LogCreated(payment.Id, command.MerchantId, payment.Amount, payment.Currency);
        return new CreatePaymentResult(response, Replayed: false);
    }

    private Task<IdempotencyRecord?> FindRecordAsync(string merchantId, string key, CancellationToken cancellationToken) =>
        db.IdempotencyRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.MerchantId == merchantId && r.Key == key, cancellationToken);

    private static CreatePaymentResult Replay(IdempotencyRecord record, string requestHash)
    {
        if (!string.Equals(record.RequestHash, requestHash, StringComparison.Ordinal))
        {
            throw new ConflictException(
                "Idempotency key reused",
                "This Idempotency-Key was already used with a different request payload. Use a new key for a new payment.");
        }

        var original = JsonSerializer.Deserialize<PaymentResponse>(record.ResponseBody, LedgerJson.Options)
            ?? throw new InvalidOperationException($"Stored response for idempotency record {record.Id} is empty.");
        return new CreatePaymentResult(original, Replayed: true);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Created payment {PaymentId} for {MerchantId}: {Amount} {Currency}")]
    private partial void LogCreated(Guid paymentId, string merchantId, long amount, string currency);

    [LoggerMessage(Level = LogLevel.Information, Message = "Idempotency key {IdempotencyKey} for {MerchantId} lost a concurrent insert; replaying the winner")]
    private partial void LogLostRace(string merchantId, string idempotencyKey);
}
