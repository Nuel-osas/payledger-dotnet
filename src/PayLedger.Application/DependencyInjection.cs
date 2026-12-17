using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PayLedger.Application.Payments;
using PayLedger.Application.Payments.CreatePayment;
using PayLedger.Application.Payments.Submission;
using PayLedger.Application.Transactions;
using PayLedger.Application.Webhooks;

namespace PayLedger.Application;

public static class DependencyInjection
{
    /// <summary>Registers handlers and validators. Options are bound by the host (see Infrastructure).</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, ServiceLifetime.Singleton);

        services.AddScoped<CreatePaymentHandler>();
        services.AddScoped<GetPaymentHandler>();
        services.AddScoped<ListTransactionsHandler>();
        services.AddScoped<ProcessWebhookHandler>();
        services.AddScoped<PaymentSubmissionProcessor>();
        services.AddSingleton<WebhookSignatureVerifier>();

        return services;
    }
}
