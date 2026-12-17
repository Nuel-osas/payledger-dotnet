using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PayLedger.Application.Abstractions;
using PayLedger.Application.Idempotency;
using PayLedger.Application.Webhooks;
using PayLedger.Domain.Payments;

namespace PayLedger.Infrastructure.Persistence;

/// <summary>
/// The shared model. Each database provider gets its own subclass so that each keeps its own
/// migrations (SQLite and PostgreSQL generate different DDL from the same model).
/// </summary>
public abstract class LedgerDbContext(DbContextOptions options) : DbContext(options), ILedgerDbContext
{
    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<LedgerTransaction> Transactions => Set<LedgerTransaction>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<WebhookEvent> WebhookEvents => Set<WebhookEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(LedgerDbContext).Assembly);
    }
}

/// <summary>SQLite: the zero-setup default for local runs and tests.</summary>
public sealed class SqliteLedgerDbContext(DbContextOptions<SqliteLedgerDbContext> options) : LedgerDbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        // SQLite has no timestamp type. EF Core's default stores DateTimeOffset as TEXT, which SQLite
        // cannot ORDER BY or compare correctly, and keyset pagination needs both. UTC ticks in an
        // INTEGER column are exact, sortable and comparable.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }
}

/// <summary>PostgreSQL: native timestamptz columns, identity keys.</summary>
public sealed class PostgresLedgerDbContext(DbContextOptions<PostgresLedgerDbContext> options) : LedgerDbContext(options);

/// <summary>Stores a <see cref="DateTimeOffset"/> as its UTC ticks.</summary>
public sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
    value => value.UtcTicks,
    ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
