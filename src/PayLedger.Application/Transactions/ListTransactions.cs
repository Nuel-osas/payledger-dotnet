using FluentValidation;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Transactions;

/// <summary>One ledger entry as returned by GET /api/v1/transactions.</summary>
public sealed record TransactionResponse
{
    /// <summary>Ledger entry id. Increases with insertion order.</summary>
    public required long Id { get; init; }

    public required Guid PaymentId { get; init; }

    /// <summary>What happened: created, processing, succeeded, failed or refunded.</summary>
    public required TransactionType Type { get; init; }

    /// <summary>Payment amount in the currency's minor unit.</summary>
    public required long Amount { get; init; }

    public required string Currency { get; init; }

    /// <summary>The payment's status now (which may be later than this entry).</summary>
    public required PaymentStatus PaymentStatus { get; init; }

    public string? ProviderReference { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>A page of ledger entries, newest first.</summary>
public sealed record TransactionPage
{
    public required IReadOnlyList<TransactionResponse> Data { get; init; }

    /// <summary>Pass as <c>cursor</c> to get the next page. Null on the last page.</summary>
    public string? NextCursor { get; init; }

    public required bool HasMore { get; init; }
}

public sealed record ListTransactionsQuery(string MerchantId, int? Limit, string? Cursor)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

public sealed class ListTransactionsValidator : AbstractValidator<ListTransactionsQuery>
{
    public ListTransactionsValidator()
    {
        RuleFor(q => q.MerchantId).NotEmpty();

        RuleFor(q => q.Limit)
            .InclusiveBetween(1, ListTransactionsQuery.MaxLimit)
            .When(q => q.Limit.HasValue)
            .OverridePropertyName("limit");

        RuleFor(q => q.Cursor)
            .Must(c => TransactionCursor.TryDecode(c, out _))
            .When(q => q.Cursor is not null)
            .WithMessage("The cursor is not valid. Pass the nextCursor value from the previous page unchanged.")
            .OverridePropertyName("cursor");
    }
}
