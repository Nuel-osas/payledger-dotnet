using FluentValidation;
using PayLedger.Application.Idempotency;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Payments.CreatePayment;

public sealed class CreatePaymentValidator : AbstractValidator<CreatePaymentCommand>
{
    public CreatePaymentValidator()
    {
        RuleFor(c => c.MerchantId).NotEmpty();

        RuleFor(c => c.IdempotencyKey)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("The Idempotency-Key header is required.")
            .MaximumLength(IdempotencyRecord.KeyMaxLength)
            .Matches("^[\\x21-\\x7E]+$").WithMessage("The Idempotency-Key header must be printable ASCII without spaces.")
            .OverridePropertyName("Idempotency-Key");

        RuleFor(c => c.Request.Amount)
            .GreaterThan(0)
            .LessThanOrEqualTo(Payment.MaxAmount)
            .OverridePropertyName("amount");

        RuleFor(c => c.Request.Currency)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Matches("^[A-Z]{3}$").WithMessage("Currency must be a three-letter ISO 4217 code in upper case, for example USD.")
            .OverridePropertyName("currency");

        RuleFor(c => c.Request.Description)
            .MaximumLength(Payment.DescriptionMaxLength)
            .OverridePropertyName("description");
    }
}
