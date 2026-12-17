using System.Collections.Concurrent;
using PayLedger.Application.Abstractions;
using PayLedger.Domain.Payments;

namespace PayLedger.IntegrationTests.Infrastructure;

/// <summary>Records submissions and answers with whatever the test scripted.</summary>
public sealed class FakePaymentProviderClient : IPaymentProviderClient
{
    public ConcurrentQueue<ProviderPaymentRequest> Requests { get; } = new();

    /// <summary>Returns the result, or throws, for a submission. Defaults to "accepted, processing".</summary>
    public Func<ProviderPaymentRequest, ProviderPaymentResult> Respond { get; set; } =
        request => new ProviderPaymentResult($"prov_{request.PaymentId:N}", PaymentStatus.Processing);

    public Task<ProviderPaymentResult> SubmitAsync(ProviderPaymentRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        return Task.FromResult(Respond(request));
    }
}
