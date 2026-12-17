using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PayLedger.Application.Idempotency;
using PayLedger.Application.Webhooks;
using PayLedger.Domain.Payments;

namespace PayLedger.Infrastructure.Persistence;

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.ToTable("Payments");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.MerchantId).HasMaxLength(Payment.MerchantIdMaxLength).IsRequired();
        builder.Property(p => p.Currency).HasMaxLength(3).IsRequired();
        builder.Property(p => p.Description).HasMaxLength(Payment.DescriptionMaxLength);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(p => p.ProviderReference).HasMaxLength(Payment.ProviderReferenceMaxLength);
        builder.Property(p => p.Version).IsConcurrencyToken();

        builder.HasMany(p => p.Transactions)
            .WithOne(t => t.Payment)
            .HasForeignKey(t => t.PaymentId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(p => p.Transactions).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(p => new { p.MerchantId, p.CreatedAt, p.Id });
        builder.HasIndex(p => p.ProviderReference).IsUnique();

        // The submission worker's only query: pending payments that are due, oldest first.
        builder.HasIndex(p => new { p.Status, p.NextSubmissionAt });
    }
}

internal sealed class LedgerTransactionConfiguration : IEntityTypeConfiguration<LedgerTransaction>
{
    public void Configure(EntityTypeBuilder<LedgerTransaction> builder)
    {
        builder.ToTable("Transactions");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedOnAdd();
        builder.Property(t => t.MerchantId).HasMaxLength(Payment.MerchantIdMaxLength).IsRequired();
        builder.Property(t => t.Type).HasConversion<string>().HasMaxLength(16);
        builder.Property(t => t.Currency).HasMaxLength(3).IsRequired();

        // Keyset pagination: WHERE MerchantId = @m AND (CreatedAt, Id) < (@c, @i)
        // ORDER BY CreatedAt DESC, Id DESC LIMIT n. The index serves the filter, the order and the limit,
        // so a page reads n + 1 index entries however deep it is.
        builder.HasIndex(t => new { t.MerchantId, t.CreatedAt, t.Id });
        builder.HasIndex(t => t.PaymentId);
    }
}

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("IdempotencyRecords");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.MerchantId).HasMaxLength(Payment.MerchantIdMaxLength).IsRequired();
        builder.Property(r => r.Key).HasMaxLength(IdempotencyRecord.KeyMaxLength).IsRequired();
        builder.Property(r => r.RequestHash).HasMaxLength(64).IsRequired();
        builder.Property(r => r.ResponseBody).IsRequired();

        // The arbiter for concurrent retries: one key, one payment, per merchant.
        builder.HasIndex(r => new { r.MerchantId, r.Key }).IsUnique();
    }
}

internal sealed class WebhookEventConfiguration : IEntityTypeConfiguration<WebhookEvent>
{
    public void Configure(EntityTypeBuilder<WebhookEvent> builder)
    {
        builder.ToTable("WebhookEvents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.EventId).HasMaxLength(WebhookEvent.EventIdMaxLength).IsRequired();
        builder.Property(e => e.Type).HasMaxLength(WebhookEvent.TypeMaxLength).IsRequired();
        builder.Property(e => e.Outcome).HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.Payload).IsRequired();

        // The arbiter for redeliveries: an event id is processed once.
        builder.HasIndex(e => e.EventId).IsUnique();
        builder.HasIndex(e => e.PaymentId);
    }
}
