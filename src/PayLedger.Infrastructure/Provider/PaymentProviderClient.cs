using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Common;
using PayLedger.Domain.Payments;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace PayLedger.Infrastructure.Provider;

/// <summary>
/// Typed HttpClient for the provider. Timeouts, retries and the circuit breaker live in the
/// resilience pipeline registered with it (see <see cref="ProviderServiceCollectionExtensions"/>);
/// this class only shapes requests and translates failures.
/// </summary>
internal sealed partial class PaymentProviderClient(HttpClient http, ILogger<PaymentProviderClient> logger) : IPaymentProviderClient
{
    public const string IdempotencyHeader = "Idempotency-Key";

    private readonly ILogger _logger = logger;

    public async Task<ProviderPaymentResult> SubmitAsync(ProviderPaymentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var message = new HttpRequestMessage(HttpMethod.Post, "v1/payments")
        {
            Content = JsonContent.Create(
                new SubmitPaymentBody(request.PaymentId, request.Amount, request.Currency, request.Description),
                options: LedgerJson.Options),
        };

        // The provider de-duplicates on this key. It is what makes retrying a POST safe: a retry after a
        // timeout cannot create a second charge, even if the first attempt actually succeeded.
        message.Headers.Add(IdempotencyHeader, request.PaymentId.ToString("N"));

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var transient = IsTransient(response.StatusCode);
                LogRejected(request.PaymentId, (int)response.StatusCode, transient);
                throw new PaymentProviderException(
                    $"The provider answered {(int)response.StatusCode} for payment {request.PaymentId}.",
                    transient);
            }

            var body = await response.Content.ReadFromJsonAsync<SubmitPaymentResponse>(LedgerJson.Options, cancellationToken);
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
            {
                throw new PaymentProviderException($"The provider returned no id for payment {request.PaymentId}.", isTransient: true);
            }

            return new ProviderPaymentResult(body.Id, body.Status);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or BrokenCircuitException or JsonException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Unreachable, timed out, circuit open or garbled: the outcome is unknown, so it is transient.
            throw new PaymentProviderException($"The provider could not be reached for payment {request.PaymentId}: {ex.Message}", isTransient: true, ex);
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.Conflict
        || (int)status >= 500;

    private sealed record SubmitPaymentBody(Guid Reference, long Amount, string Currency, string? Description);

    private sealed record SubmitPaymentResponse(string Id, PaymentStatus Status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Provider rejected payment {PaymentId} with {StatusCode} (transient: {IsTransient})")]
    private partial void LogRejected(Guid paymentId, int statusCode, bool isTransient);
}
