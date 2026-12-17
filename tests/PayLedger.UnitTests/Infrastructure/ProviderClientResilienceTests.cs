using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PayLedger.Application.Abstractions;
using PayLedger.Domain.Payments;
using PayLedger.Infrastructure.Provider;

namespace PayLedger.UnitTests.Infrastructure;

/// <summary>
/// Exercises the real typed client and the real resilience pipeline, with only the network replaced.
/// </summary>
public sealed class ProviderClientResilienceTests
{
    private static readonly ProviderPaymentRequest Request = new(Guid.Parse("8f14e45f-ceea-467f-a0e6-1c2f3b4d5e6f"), 1999, "USD", "Order #1042");

    [Fact]
    public async Task Transient_failures_are_retried_with_the_same_idempotency_key_until_success()
    {
        var handler = new ScriptedHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadGateway, HttpStatusCode.OK);
        var client = BuildClient(handler);

        var result = await client.SubmitAsync(Request, CancellationToken.None);

        Assert.Equal(new ProviderPaymentResult("prov_123", PaymentStatus.Processing), result);
        Assert.Equal(3, handler.Calls.Count);
        Assert.All(handler.Calls, key => Assert.Equal(Request.PaymentId.ToString("N"), key));
    }

    [Fact]
    public async Task After_the_retry_budget_the_failure_surfaces_as_transient()
    {
        var handler = new ScriptedHandler(Enumerable.Repeat(HttpStatusCode.ServiceUnavailable, 10).ToArray());
        var client = BuildClient(handler);

        var error = await Assert.ThrowsAsync<PaymentProviderException>(() => client.SubmitAsync(Request, CancellationToken.None));

        Assert.True(error.IsTransient);
        Assert.Equal(1 + 3, handler.Calls.Count); // First attempt plus MaxRetryAttempts.
    }

    [Fact]
    public async Task A_definite_rejection_is_not_retried()
    {
        var handler = new ScriptedHandler(HttpStatusCode.UnprocessableEntity);
        var client = BuildClient(handler);

        var error = await Assert.ThrowsAsync<PaymentProviderException>(() => client.SubmitAsync(Request, CancellationToken.None));

        Assert.False(error.IsTransient);
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task A_hanging_attempt_is_cut_by_the_attempt_timeout_and_retried()
    {
        var handler = new ScriptedHandler(HttpStatusCode.OK) { HangFirstCalls = 1 };
        var client = BuildClient(handler, o => o.AttemptTimeout = TimeSpan.FromMilliseconds(200));

        var result = await client.SubmitAsync(Request, CancellationToken.None);

        Assert.Equal("prov_123", result.ProviderReference);
        Assert.Equal(2, handler.Calls.Count);
    }

    [Fact]
    public async Task Once_the_circuit_opens_calls_fail_fast_without_reaching_the_provider()
    {
        var handler = new ScriptedHandler(Enumerable.Repeat(HttpStatusCode.InternalServerError, 50).ToArray());
        var client = BuildClient(handler, o =>
        {
            o.CircuitMinimumThroughput = 2;
            o.CircuitFailureRatio = 0.5;
            o.CircuitBreakDuration = TimeSpan.FromMinutes(1);
        });

        await Assert.ThrowsAsync<PaymentProviderException>(() => client.SubmitAsync(Request, CancellationToken.None));
        var callsWhenOpened = handler.Calls.Count;

        var error = await Assert.ThrowsAsync<PaymentProviderException>(() => client.SubmitAsync(Request, CancellationToken.None));

        Assert.True(error.IsTransient);
        Assert.Equal(callsWhenOpened, handler.Calls.Count);
    }

    private static IPaymentProviderClient BuildClient(HttpMessageHandler handler, Action<ProviderOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<ProviderOptions>(o =>
        {
            o.BaseUrl = new Uri("http://provider.test/");
            o.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
            o.AttemptTimeout = TimeSpan.FromSeconds(5);
            o.TotalTimeout = TimeSpan.FromSeconds(10);
            configure?.Invoke(o);
        });
        services.AddPaymentProviderClient().ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider().GetRequiredService<IPaymentProviderClient>();
    }

    /// <summary>Answers each call with the next scripted status and records the idempotency key it saw.</summary>
    private sealed class ScriptedHandler(params HttpStatusCode[] script) : HttpMessageHandler
    {
        private int _next;

        public List<string?> Calls { get; } = [];

        public int HangFirstCalls { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add(request.Headers.TryGetValues(PaymentProviderClient.IdempotencyHeader, out var values) ? values.Single() : null);

            if (Calls.Count <= HangFirstCalls)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            var status = script[Math.Min(_next++, script.Length - 1)];
            var body = status == HttpStatusCode.OK ? """{"id":"prov_123","status":"processing"}""" : """{"error":"x"}""";
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
