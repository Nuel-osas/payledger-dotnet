using Microsoft.EntityFrameworkCore;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Common;

namespace PayLedger.Application.Payments;

public sealed class GetPaymentHandler(ILedgerDbContext db)
{
    /// <summary>Returns the merchant's payment. Another merchant's payment is reported as not found, never as forbidden.</summary>
    public async Task<PaymentResponse> HandleAsync(string merchantId, Guid paymentId, CancellationToken cancellationToken) =>
        await db.Payments
            .AsNoTracking()
            .Where(p => p.Id == paymentId && p.MerchantId == merchantId)
            .Select(PaymentResponse.Projection)
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException("Payment", paymentId);
}
