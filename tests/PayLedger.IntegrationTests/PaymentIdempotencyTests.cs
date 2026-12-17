using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PayLedger.Api.Endpoints;
using PayLedger.Application.Payments;
using PayLedger.Domain.Payments;
using PayLedger.IntegrationTests.Infrastructure;

namespace PayLedger.IntegrationTests;

public sealed class PaymentIdempotencyTests : ApiTestBase
{
    private static readonly object Body = new { amount = 1999, currency = "USD", description = "Order #1042" };

    [Fact]
    public async Task Create_returns_201_with_a_pending_payment_and_its_location()
    {
        using var response = await PostPaymentAsync(Acme, "key-create", Body);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var payment = await ReadAsync<PaymentResponse>(response);
        Assert.NotNull(payment);
        Assert.Equal(1999, payment.Amount);
        Assert.Equal("USD", payment.Currency);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal($"/api/v1/payments/{payment.Id}", response.Headers.Location?.OriginalString);
        Assert.False(response.Headers.Contains(PaymentEndpoints.ReplayedHeader));
    }

    [Fact]
    public async Task Retry_with_same_key_and_payload_replays_the_original_response_and_creates_nothing()
    {
        using var first = await PostPaymentAsync(Acme, "key-retry", Body);
        Factory.Clock.Advance(TimeSpan.FromMinutes(5)); // A later retry must still see the original timestamps.

        // Same payment, different JSON formatting and property order: still the same request.
        using var retry = await PostPaymentAsync(Acme, "key-retry", new { description = "Order #1042", currency = "USD", amount = 1999 });

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.Equal("true", Assert.Single(retry.Headers.GetValues(PaymentEndpoints.ReplayedHeader)));
        Assert.Equal(await first.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.Location, retry.Headers.Location);

        var (payments, entries) = await CountRowsAsync();
        Assert.Equal(1, payments);
        Assert.Equal(1, entries);
    }

    [Fact]
    public async Task Reusing_a_key_with_a_different_payload_is_409_problem_details()
    {
        using var first = await PostPaymentAsync(Acme, "key-mismatch", Body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        using var conflict = await PostPaymentAsync(Acme, "key-mismatch", new { amount = 2500, currency = "USD", description = "Order #1042" });

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType?.MediaType);
        var problem = await ReadAsync<ProblemDetails>(conflict);
        Assert.Equal(409, problem?.Status);
        Assert.Equal("Idempotency key reused", problem?.Title);
        Assert.True(problem?.Extensions.ContainsKey("traceId"));

        var (payments, _) = await CountRowsAsync();
        Assert.Equal(1, payments);
    }

    [Fact]
    public async Task Concurrent_retries_with_one_key_create_exactly_one_payment()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostPaymentAsync(Acme, "key-race", Body)));

        try
        {
            Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
            var ids = await Task.WhenAll(responses.Select(async r => (await ReadAsync<PaymentResponse>(r))!.Id));
            Assert.Single(ids.Distinct());
            Assert.Single(responses, r => !r.Headers.Contains(PaymentEndpoints.ReplayedHeader));

            var (payments, entries) = await CountRowsAsync();
            Assert.Equal(1, payments);
            Assert.Equal(1, entries);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Keys_are_scoped_to_the_merchant()
    {
        using var acme = await PostPaymentAsync(Acme, "shared-key", Body);
        using var globex = await PostPaymentAsync(Globex, "shared-key", new { amount = 5000, currency = "EUR" });

        Assert.Equal(HttpStatusCode.Created, acme.StatusCode);
        Assert.Equal(HttpStatusCode.Created, globex.StatusCode);
        Assert.NotEqual((await ReadAsync<PaymentResponse>(acme))!.Id, (await ReadAsync<PaymentResponse>(globex))!.Id);
    }

    [Fact]
    public async Task Missing_key_and_invalid_body_return_validation_problem_details()
    {
        using var response = await PostPaymentAsync(Acme, idempotencyKey: null, new { amount = 0, currency = "usd" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadAsync<ValidationProblemDetails>(response);
        Assert.NotNull(problem);
        Assert.Equal(["The Idempotency-Key header is required."], problem.Errors["Idempotency-Key"]);
        Assert.Contains("amount", problem.Errors.Keys);
        Assert.Contains("currency", problem.Errors.Keys);
    }

    [Fact]
    public async Task Requests_without_a_valid_api_key_are_401()
    {
        using var anonymous = Factory.CreateClient();
        using var wrongKey = Factory.CreateMerchantClient("not-a-key");

        using var noKey = await PostPaymentAsync(anonymous, "k", Body);
        using var badKey = await wrongKey.GetAsync("/api/v1/transactions");

        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, badKey.StatusCode);
    }

    [Fact]
    public async Task A_merchant_cannot_read_another_merchants_payment()
    {
        var payment = await CreatePaymentAsync(Acme);

        using var own = await Acme.GetAsync($"/api/v1/payments/{payment.Id}");
        using var other = await Globex.GetAsync($"/api/v1/payments/{payment.Id}");

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    private Task<(int Payments, int Entries)> CountRowsAsync() =>
        Factory.WithDbAsync(async db => (await db.Payments.CountAsync(), await db.Transactions.CountAsync()));
}
