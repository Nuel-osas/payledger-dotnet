using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PayLedger.Application.Common;
using PayLedger.Application.Payments;
using PayLedger.Application.Webhooks;

namespace PayLedger.IntegrationTests.Infrastructure;

/// <summary>A fresh app and database for every test, so tests never see each other's rows.</summary>
public abstract class ApiTestBase : IAsyncLifetime
{
    protected PayLedgerApiFactory Factory { get; } = new();

    protected HttpClient Acme { get; private set; } = null!;

    protected HttpClient Globex { get; private set; } = null!;

    public Task InitializeAsync()
    {
        Acme = Factory.CreateMerchantClient(PayLedgerApiFactory.AcmeKey);
        Globex = Factory.CreateMerchantClient(PayLedgerApiFactory.GlobexKey);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        Acme.Dispose();
        Globex.Dispose();
        await Factory.DisposeAsync();
    }

    protected static Task<HttpResponseMessage> PostPaymentAsync(HttpClient client, string? idempotencyKey, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments")
        {
            Content = JsonContent.Create(body),
        };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return client.SendAsync(request);
    }

    protected async Task<PaymentResponse> CreatePaymentAsync(HttpClient? client = null, long amount = 1999)
    {
        using var response = await PostPaymentAsync(client ?? Acme, Guid.NewGuid().ToString(), new { amount, currency = "USD" });
        response.EnsureSuccessStatusCode();
        return (await ReadAsync<PaymentResponse>(response))!;
    }

    protected Task<HttpResponseMessage> SendWebhookAsync(
        string eventId,
        string type,
        Guid paymentId,
        string? providerReference = null,
        long? timestamp = null,
        string secret = PayLedgerApiFactory.WebhookSecret,
        Func<string, string>? tamperAfterSigning = null)
    {
        var body = JsonSerializer.Serialize(new { id = eventId, type, data = new { paymentId, providerReference } }, LedgerJson.Options);

        var t = timestamp ?? Factory.Clock.GetUtcNow().ToUnixTimeSeconds();
        var signature = WebhookSignatureVerifier.CreateHeader(secret, t, Encoding.UTF8.GetBytes(body));
        var sent = tamperAfterSigning?.Invoke(body) ?? body;

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/provider")
        {
            Content = new StringContent(sent, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(WebhookSignatureVerifier.HeaderName, signature);
        return Factory.CreateClient().SendAsync(request);
    }

    protected static Task<T?> ReadAsync<T>(HttpResponseMessage response) =>
        response.Content.ReadFromJsonAsync<T>(LedgerJson.Options);
}
