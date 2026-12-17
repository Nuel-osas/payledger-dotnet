using Microsoft.EntityFrameworkCore;

namespace PayLedger.Application.Abstractions;

/// <summary>
/// Recognises provider-specific database errors. Unique constraints are the de-duplication primitive
/// for idempotency keys and webhook event ids, so the handlers need to know when one fired.
/// </summary>
public interface IDbExceptionClassifier
{
    bool IsUniqueViolation(DbUpdateException exception);
}
