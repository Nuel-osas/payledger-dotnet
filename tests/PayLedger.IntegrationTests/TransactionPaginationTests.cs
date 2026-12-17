using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PayLedger.Application.Common;
using PayLedger.Application.Transactions;
using PayLedger.IntegrationTests.Infrastructure;

namespace PayLedger.IntegrationTests;

public sealed class TransactionPaginationTests : ApiTestBase
{
    [Fact]
    public async Task Cursor_pages_return_every_entry_exactly_once_newest_first_even_when_timestamps_tie()
    {
        // 4 payments at one instant and 3 at the next: ties on CreatedAt must be broken by Id.
        for (var i = 0; i < 4; i++)
        {
            await CreatePaymentAsync(amount: 100 + i);
        }

        Factory.Clock.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < 3; i++)
        {
            await CreatePaymentAsync(amount: 200 + i);
        }

        var expected = await Factory.WithDbAsync(db => db.Transactions
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Select(t => t.Id)
            .ToListAsync());
        Assert.Equal(7, expected.Count);

        var pages = await WalkAsync(Acme, limit: 3);

        Assert.Equal([3, 3, 1], pages.Select(p => p.Data.Count));
        Assert.Equal([true, true, false], pages.Select(p => p.HasMore));
        Assert.Null(pages[^1].NextCursor);
        Assert.Equal(expected, pages.SelectMany(p => p.Data).Select(t => t.Id));
    }

    [Fact]
    public async Task Entries_written_while_paging_do_not_shift_or_repeat_earlier_pages()
    {
        for (var i = 0; i < 4; i++)
        {
            await CreatePaymentAsync();
        }

        var first = (await Acme.GetFromJsonAsync<TransactionPage>("/api/v1/transactions?limit=2", LedgerJson.Options))!;

        // New entries arrive at the head of the list mid-walk; OFFSET paging would now repeat rows.
        Factory.Clock.Advance(TimeSpan.FromSeconds(1));
        await CreatePaymentAsync();
        await CreatePaymentAsync();

        var second = (await Acme.GetFromJsonAsync<TransactionPage>(
            $"/api/v1/transactions?limit=2&cursor={first.NextCursor}", LedgerJson.Options))!;

        Assert.Empty(first.Data.Select(t => t.Id).Intersect(second.Data.Select(t => t.Id)));
        Assert.All(second.Data, t => Assert.True(t.Id < first.Data[^1].Id));
    }

    [Fact]
    public async Task Pages_only_contain_the_callers_entries()
    {
        await CreatePaymentAsync(Acme);
        await CreatePaymentAsync(Globex);
        await CreatePaymentAsync(Globex);

        var acme = await WalkAsync(Acme, limit: 50);
        var globex = await WalkAsync(Globex, limit: 50);

        Assert.Single(acme.SelectMany(p => p.Data));
        Assert.Equal(2, globex.SelectMany(p => p.Data).Count());
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=201")]
    [InlineData("cursor=not-a-cursor")]
    [InlineData("cursor=djk6MTox")] // Well-formed base64url of "v9:1:1": an unknown cursor version.
    public async Task Invalid_limit_or_cursor_is_a_validation_problem(string query)
    {
        using var response = await Acme.GetAsync($"/api/v1/transactions?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadAsync<ValidationProblemDetails>(response);
        Assert.NotEmpty(problem!.Errors);
    }

    [Fact]
    public async Task A_page_is_one_query_that_projects_the_payment_join_with_no_tracking()
    {
        await CreatePaymentAsync();

        var sql = await Factory.WithDbAsync(db =>
            Task.FromResult(ListTransactionsHandler.BuildQuery(db, PayLedgerApiFactory.AcmeMerchant, cursor: null, limit: 50).ToQueryString()));

        // One statement (one round trip), one JOIN for the payment columns: no N+1, no lazy loads.
        // The LIMIT is applied before the JOIN, so only the page's rows are joined.
        Assert.True(CountOccurrences(sql, "JOIN") == 1, sql);
        Assert.True(sql.IndexOf("LIMIT", StringComparison.Ordinal) < sql.IndexOf("JOIN", StringComparison.Ordinal), sql);
    }

    [SkippableSqliteFact]
    public async Task Every_page_including_deep_ones_is_an_index_seek_without_a_sort()
    {
        for (var i = 0; i < 5; i++)
        {
            await CreatePaymentAsync();
        }

        var cursor = new TransactionCursor(Factory.Clock.GetUtcNow(), 3).Encode();

        foreach (var pageCursor in new[] { null, cursor })
        {
            var plan = await Factory.WithDbAsync(async db =>
            {
                await using var command = ListTransactionsHandler.BuildQuery(db, PayLedgerApiFactory.AcmeMerchant, pageCursor, 50).CreateDbCommand();
                command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
                await db.Database.OpenConnectionAsync();
                try
                {
                    var details = new List<string>();
                    await using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        details.Add(reader.GetString(reader.GetOrdinal("detail")));
                    }

                    return string.Join(" | ", details);
                }
                finally
                {
                    await db.Database.CloseConnectionAsync();
                }
            });

            // The composite index serves the merchant filter, the cursor range and the ORDER BY.
            Assert.Contains("USING INDEX IX_Transactions_MerchantId_CreatedAt_Id (MerchantId=?", plan, StringComparison.Ordinal);
            if (pageCursor is not null)
            {
                Assert.Contains("CreatedAt<?", plan, StringComparison.Ordinal);
            }

            // No sort step and no full scan of either table. ("SCAN t0" is the page subquery: at most limit + 1 rows.)
            Assert.DoesNotContain("TEMP B-TREE", plan, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"SCAN (t|p|Transactions|Payments)\b", plan);
            Assert.Matches(@"SEARCH p USING (INTEGER PRIMARY KEY|INDEX sqlite_autoindex_Payments_1) \(", plan);
        }
    }

    private static async Task<List<TransactionPage>> WalkAsync(HttpClient client, int limit)
    {
        var pages = new List<TransactionPage>();
        string? cursor = null;
        do
        {
            var url = cursor is null ? $"/api/v1/transactions?limit={limit}" : $"/api/v1/transactions?limit={limit}&cursor={cursor}";
            var page = (await client.GetFromJsonAsync<TransactionPage>(url, LedgerJson.Options))!;
            pages.Add(page);
            cursor = page.NextCursor;
        }
        while (cursor is not null && pages.Count < 100);

        return pages;
    }

    private static int CountOccurrences(string text, string word) =>
        (text.Length - text.Replace(word, string.Empty, StringComparison.Ordinal).Length) / word.Length;
}

/// <summary>A fact that only runs on SQLite, since query-plan text is provider-specific.</summary>
public sealed class SkippableSqliteFactAttribute : FactAttribute
{
    public SkippableSqliteFactAttribute()
    {
        if (PayLedgerApiFactory.UsesPostgres)
        {
            Skip = "SQLite query-plan check; the PostgreSQL run covers behaviour only.";
        }
    }
}
