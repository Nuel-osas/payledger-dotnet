using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PayLedger.Application.Payments;
using PayLedger.Application.Webhooks;
using PayLedger.Domain.Payments;
using PayLedger.IntegrationTests.Infrastructure;

namespace PayLedger.IntegrationTests;

public sealed class WebhookTests : ApiTestBase
{
    [Fact]
    public async Task A_signed_event_moves_the_payment_forward_and_is_recorded()
    {
        var payment = await CreatePaymentAsync();

        using var response = await SendWebhookAsync("evt_1", "payment.succeeded", payment.Id, providerReference: "prov_abc");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await ReadAsync<WebhookResult>(response);
        Assert.Equal(new WebhookResult("evt_1", WebhookOutcome.Applied, PaymentStatus.Succeeded), result);

        var stored = await GetPaymentAsync(payment.Id);
        Assert.Equal(PaymentStatus.Succeeded, stored.Status);
        Assert.Equal("prov_abc", stored.ProviderReference);
        Assert.Equal([TransactionType.Created, TransactionType.Succeeded], await EntryTypesAsync(payment.Id));
    }

    [Fact]
    public async Task A_duplicate_event_id_is_acknowledged_once_and_applied_once()
    {
        var payment = await CreatePaymentAsync();

        using var first = await SendWebhookAsync("evt_dup", "payment.succeeded", payment.Id);
        using var second = await SendWebhookAsync("evt_dup", "payment.succeeded", payment.Id);

        Assert.Equal(WebhookOutcome.Applied, (await ReadAsync<WebhookResult>(first))!.Outcome);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(WebhookOutcome.Duplicate, (await ReadAsync<WebhookResult>(second))!.Outcome);

        Assert.Equal(1, await Factory.WithDbAsync(db => db.WebhookEvents.CountAsync(e => e.EventId == "evt_dup")));
        Assert.Equal([TransactionType.Created, TransactionType.Succeeded], await EntryTypesAsync(payment.Id));
    }

    [Fact]
    public async Task Concurrent_deliveries_of_one_event_apply_it_once()
    {
        var payment = await CreatePaymentAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => SendWebhookAsync("evt_race", "payment.succeeded", payment.Id)));
        var outcomes = await Task.WhenAll(responses.Select(async r => (await ReadAsync<WebhookResult>(r))!.Outcome));
        foreach (var response in responses)
        {
            response.Dispose();
        }

        Assert.Single(outcomes, o => o == WebhookOutcome.Applied);
        Assert.All(outcomes.Where(o => o != WebhookOutcome.Applied), o => Assert.Equal(WebhookOutcome.Duplicate, o));
        Assert.Equal([TransactionType.Created, TransactionType.Succeeded], await EntryTypesAsync(payment.Id));
    }

    [Fact]
    public async Task An_out_of_order_event_is_ignored_and_never_moves_the_payment_backwards()
    {
        var payment = await CreatePaymentAsync();

        using var succeeded = await SendWebhookAsync("evt_a", "payment.succeeded", payment.Id);
        using var lateProcessing = await SendWebhookAsync("evt_b", "payment.processing", payment.Id);

        Assert.Equal(HttpStatusCode.OK, lateProcessing.StatusCode);
        Assert.Equal(
            new WebhookResult("evt_b", WebhookOutcome.Ignored, PaymentStatus.Succeeded),
            await ReadAsync<WebhookResult>(lateProcessing));
        Assert.Equal(PaymentStatus.Succeeded, (await GetPaymentAsync(payment.Id)).Status);
        Assert.Equal([TransactionType.Created, TransactionType.Succeeded], await EntryTypesAsync(payment.Id));
    }

    [Fact]
    public async Task A_contradictory_terminal_event_is_recorded_as_conflict_and_changes_nothing()
    {
        var payment = await CreatePaymentAsync();

        using var failed = await SendWebhookAsync("evt_f", "payment.failed", payment.Id);
        using var succeeded = await SendWebhookAsync("evt_s", "payment.succeeded", payment.Id);

        Assert.Equal(WebhookOutcome.Conflict, (await ReadAsync<WebhookResult>(succeeded))!.Outcome);
        Assert.Equal(PaymentStatus.Failed, (await GetPaymentAsync(payment.Id)).Status);
    }

    [Fact]
    public async Task A_refund_that_arrives_before_success_still_lands_and_the_late_success_is_ignored()
    {
        var payment = await CreatePaymentAsync();

        using var refunded = await SendWebhookAsync("evt_r", "payment.refunded", payment.Id);
        using var lateSuccess = await SendWebhookAsync("evt_s", "payment.succeeded", payment.Id);

        Assert.Equal(WebhookOutcome.Applied, (await ReadAsync<WebhookResult>(refunded))!.Outcome);
        Assert.Equal(WebhookOutcome.Ignored, (await ReadAsync<WebhookResult>(lateSuccess))!.Outcome);
        Assert.Equal(PaymentStatus.Refunded, (await GetPaymentAsync(payment.Id)).Status);
    }

    [Fact]
    public async Task An_invalid_signature_is_401_and_nothing_is_recorded()
    {
        var payment = await CreatePaymentAsync();

        using var wrongSecret = await SendWebhookAsync("evt_x", "payment.succeeded", payment.Id, secret: "some-other-secret-with-enough-length-123");

        Assert.Equal(HttpStatusCode.Unauthorized, wrongSecret.StatusCode);
        Assert.Equal("application/problem+json", wrongSecret.Content.Headers.ContentType?.MediaType);
        Assert.Equal(PaymentStatus.Pending, (await GetPaymentAsync(payment.Id)).Status);
        Assert.Equal(0, await Factory.WithDbAsync(db => db.WebhookEvents.CountAsync()));
    }

    [Fact]
    public async Task A_body_changed_after_signing_is_rejected()
    {
        var payment = await CreatePaymentAsync();

        using var tampered = await SendWebhookAsync(
            "evt_t",
            "payment.failed",
            payment.Id,
            tamperAfterSigning: body => body.Replace("payment.failed", "payment.succeeded", StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.Unauthorized, tampered.StatusCode);
        Assert.Equal(PaymentStatus.Pending, (await GetPaymentAsync(payment.Id)).Status);
    }

    [Fact]
    public async Task A_correctly_signed_but_stale_event_is_rejected_as_a_replay()
    {
        var payment = await CreatePaymentAsync();
        var sixMinutesAgo = Factory.Clock.GetUtcNow().AddMinutes(-6).ToUnixTimeSeconds();

        using var replay = await SendWebhookAsync("evt_old", "payment.succeeded", payment.Id, timestamp: sixMinutesAgo);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        var problem = await ReadAsync<ProblemDetails>(replay);
        Assert.Contains("outside the allowed window", problem?.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_event_for_an_unknown_payment_is_404_and_not_recorded_so_a_redelivery_can_succeed()
    {
        using var response = await SendWebhookAsync("evt_unknown", "payment.succeeded", Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await Factory.WithDbAsync(db => db.WebhookEvents.CountAsync()));
    }

    private async Task<PaymentResponse> GetPaymentAsync(Guid id) =>
        (await Acme.GetFromJsonAsync<PaymentResponse>($"/api/v1/payments/{id}", Application.Common.LedgerJson.Options))!;

    private Task<TransactionType[]> EntryTypesAsync(Guid paymentId) =>
        Factory.WithDbAsync(db => db.Transactions
            .Where(t => t.PaymentId == paymentId)
            .OrderBy(t => t.Id)
            .Select(t => t.Type)
            .ToArrayAsync());
}
