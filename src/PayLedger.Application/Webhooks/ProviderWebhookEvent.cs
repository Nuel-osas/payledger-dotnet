using FluentValidation;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Webhooks;

/// <summary>The JSON body a provider sends to POST /api/v1/webhooks/provider.</summary>
public sealed record ProviderWebhookEvent
{
    /// <summary>The provider's unique event id. Redeliveries reuse it.</summary>
    /// <example>evt_1Q2w3E4r</example>
    public required string Id { get; init; }

    /// <summary>payment.processing, payment.succeeded, payment.failed or payment.refunded.</summary>
    /// <example>payment.succeeded</example>
    public required string Type { get; init; }

    public required ProviderWebhookData Data { get; init; }

    public bool TryGetTargetStatus(out PaymentStatus status)
    {
        (var known, status) = Type switch
        {
            "payment.processing" => (true, PaymentStatus.Processing),
            "payment.succeeded" => (true, PaymentStatus.Succeeded),
            "payment.failed" => (true, PaymentStatus.Failed),
            "payment.refunded" => (true, PaymentStatus.Refunded),
            _ => (false, default),
        };
        return known;
    }
}

public sealed record ProviderWebhookData
{
    /// <summary>PayLedger's payment id, which the provider received when the payment was submitted.</summary>
    public required Guid PaymentId { get; init; }

    /// <summary>The provider's own id for the payment.</summary>
    /// <example>prov_8f14e45f</example>
    public string? ProviderReference { get; init; }
}

/// <summary>The result returned to the provider.</summary>
public sealed record WebhookResult(string EventId, WebhookOutcome Outcome, PaymentStatus? PaymentStatus);

public sealed class ProviderWebhookEventValidator : AbstractValidator<ProviderWebhookEvent>
{
    public ProviderWebhookEventValidator()
    {
        RuleFor(e => e.Id).NotEmpty().MaximumLength(WebhookEvent.EventIdMaxLength).OverridePropertyName("id");
        RuleFor(e => e.Type).NotEmpty().MaximumLength(WebhookEvent.TypeMaxLength).OverridePropertyName("type");
        RuleFor(e => e.Data).NotNull().OverridePropertyName("data");
        When(e => e.Data is not null, () =>
        {
            RuleFor(e => e.Data.PaymentId).NotEmpty().OverridePropertyName("data.paymentId");
            RuleFor(e => e.Data.ProviderReference)
                .MaximumLength(Payment.ProviderReferenceMaxLength)
                .OverridePropertyName("data.providerReference");
        });
    }
}
