using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using PayLedger.Application.Abstractions;
using Polly;

namespace PayLedger.Infrastructure.Provider;

public static class ProviderServiceCollectionExtensions
{
    /// <summary>
    /// Registers the provider's typed HttpClient behind <see cref="IPaymentProviderClient"/>, with a
    /// resilience pipeline. Returns the builder so tests can swap the primary handler.
    /// </summary>
    /// <remarks>
    /// Strategies run outside-in:
    /// <code>
    /// total timeout ─► retry (exponential + jitter) ─► circuit breaker ─► attempt timeout ─► HTTP
    /// </code>
    /// The total timeout caps the whole call. Each attempt has its own timeout, and a timed-out attempt
    /// counts as a failure the retry can handle. The circuit breaker sits inside the retry so that every
    /// attempt is recorded and, once the provider is clearly down, attempts fail fast without a network
    /// call. Jitter spreads retries from many payments so they do not hit a recovering provider in step.
    /// </remarks>
    public static IHttpClientBuilder AddPaymentProviderClient(this IServiceCollection services)
    {
        var builder = services.AddHttpClient<IPaymentProviderClient, PaymentProviderClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<ProviderOptions>>().Value;
            client.BaseAddress = options.BaseUrl
                ?? throw new InvalidOperationException("Provider:BaseUrl is not configured.");

            // The resilience pipeline owns every timeout; HttpClient's own 100 s default would cut across it.
            client.Timeout = Timeout.InfiniteTimeSpan;
        });

        builder.AddResilienceHandler("payment-provider", (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<ProviderOptions>>().Value;

            pipeline
                .AddTimeout(options.TotalTimeout)
                .AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = options.MaxRetryAttempts,
                    Delay = options.RetryBaseDelay,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    ShouldRetryAfterHeader = true,
                })
                .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
                {
                    FailureRatio = options.CircuitFailureRatio,
                    MinimumThroughput = options.CircuitMinimumThroughput,
                    SamplingDuration = options.CircuitSamplingDuration,
                    BreakDuration = options.CircuitBreakDuration,
                })
                .AddTimeout(options.AttemptTimeout);
        });

        return builder;
    }
}
