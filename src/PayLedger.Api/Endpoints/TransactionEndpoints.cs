using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using PayLedger.Api.Authentication;
using PayLedger.Application.Transactions;

namespace PayLedger.Api.Endpoints;

public static class TransactionEndpoints
{
    public static RouteGroupBuilder MapTransactionEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/transactions", ListTransactions)
            .WithTags("Transactions")
            .WithName(nameof(ListTransactions))
            .RequireAuthorization()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return api;
    }

    /// <summary>List ledger entries, newest first (keyset pagination).</summary>
    /// <remarks>
    /// Every status change of every payment is one entry. Pages are cut by a cursor, not an offset: pass
    /// <c>nextCursor</c> from one page as <c>cursor</c> for the next. Each page is one indexed query, and
    /// entries written while you page never shift or repeat results.
    /// </remarks>
    /// <param name="limit">Page size, 1 to 200. Default 50.</param>
    /// <param name="cursor">The <c>nextCursor</c> of the previous page. Omit for the first page.</param>
    /// <param name="user">The authenticated merchant.</param>
    /// <param name="handler">Application handler.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">One page of entries.</response>
    /// <response code="400">Invalid limit or cursor.</response>
    internal static async Task<Ok<TransactionPage>> ListTransactions(
        int? limit,
        string? cursor,
        ClaimsPrincipal user,
        ListTransactionsHandler handler,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await handler.HandleAsync(new ListTransactionsQuery(user.GetMerchantId(), limit, cursor), cancellationToken));
}
