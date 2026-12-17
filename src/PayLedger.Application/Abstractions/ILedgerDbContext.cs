using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using PayLedger.Application.Idempotency;
using PayLedger.Application.Webhooks;
using PayLedger.Domain.Payments;

namespace PayLedger.Application.Abstractions;

/// <summary>
/// The unit of work the application layer writes through. Implemented by the provider-specific
/// DbContexts in Infrastructure, so handlers never know whether they run on SQLite or PostgreSQL.
/// </summary>
public interface ILedgerDbContext
{
    DbSet<Payment> Payments { get; }

    DbSet<LedgerTransaction> Transactions { get; }

    DbSet<IdempotencyRecord> IdempotencyRecords { get; }

    DbSet<WebhookEvent> WebhookEvents { get; }

    DatabaseFacade Database { get; }

    ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
