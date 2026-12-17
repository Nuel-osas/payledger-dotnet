using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PayLedger.Application.Abstractions;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Transactions;

/// <summary>Lists a merchant's ledger entries, newest first, with keyset pagination.</summary>
public sealed class ListTransactionsHandler(ILedgerDbContext db, IValidator<ListTransactionsQuery> validator)
{
    public async Task<TransactionPage> HandleAsync(ListTransactionsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var limit = query.Limit ?? ListTransactionsQuery.DefaultLimit;
        var rows = await BuildQuery(db, query.MerchantId, query.Cursor, limit).ToListAsync(cancellationToken);

        // One extra row was fetched only to learn whether another page exists.
        var hasMore = rows.Count > limit;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        return new TransactionPage
        {
            Data = rows,
            HasMore = hasMore,
            NextCursor = hasMore ? new TransactionCursor(rows[^1].CreatedAt, rows[^1].Id).Encode() : null,
        };
    }

    /// <summary>
    /// The page query. Read-only (no change tracking), projected straight to the response shape, and
    /// bounded by the (MerchantId, CreatedAt, Id) index: one SQL statement per page, whatever the page size.
    /// Public so tests can inspect the SQL and its query plan.
    /// </summary>
    public static IQueryable<TransactionResponse> BuildQuery(ILedgerDbContext db, string merchantId, string? cursor, int limit)
    {
        ArgumentNullException.ThrowIfNull(db);
        IQueryable<LedgerTransaction> rows = db.Transactions.AsNoTracking().Where(t => t.MerchantId == merchantId);

        if (TransactionCursor.TryDecode(cursor, out var after))
        {
            // Logically (CreatedAt, Id) < (c, i). Written as "CreatedAt <= c AND (CreatedAt < c OR Id < i)"
            // because PostgreSQL cannot seek on the plain OR form "CreatedAt < c OR (CreatedAt = c AND Id < i)":
            // measured on 1M rows per merchant, it read as many index rows as OFFSET (100,051 rows at depth
            // 100,000; 55 ms), while this form reads 52 rows at any depth (0.06 ms). The leading range
            // condition is the seek; the OR only filters rows that tie on c. SQLite happens to derive the
            // range itself, so both forms are fast there. See scripts/bench_pagination*. (EF Core 8 does
            // not translate row-value comparisons, which would say this directly.)
            rows = rows.Where(t => t.CreatedAt <= after.CreatedAt && (t.CreatedAt < after.CreatedAt || t.Id < after.Id));
        }

        // EF Core emits one statement: the index-driven page (LIMIT n + 1) as a subquery, then a join to
        // Payments for just those rows. The join never touches more payments than the page holds.
        return rows
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Take(limit + 1)
            .Select(t => new TransactionResponse
            {
                Id = t.Id,
                PaymentId = t.PaymentId,
                Type = t.Type,
                Amount = t.Amount,
                Currency = t.Currency,
                PaymentStatus = t.Payment.Status,
                ProviderReference = t.Payment.ProviderReference,
                CreatedAt = t.CreatedAt,
            });
    }
}
