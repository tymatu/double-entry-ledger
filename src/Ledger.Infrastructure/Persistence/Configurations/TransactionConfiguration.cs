using Ledger.Domain.Accounts;
using Ledger.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Infrastructure.Persistence.Configurations;

internal sealed class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.ToTable("transactions", t =>
        {
            t.HasCheckConstraint("ck_transactions_amount_positive", "amount > 0");
            t.HasCheckConstraint("ck_transactions_distinct_accounts", "source_account_id <> destination_account_id");
            t.HasCheckConstraint("ck_transactions_status", "status IN (0, 1, 2)"); // Pending = 0, Posted = 1, Failed = 2
        });

        builder.HasKey(t => t.Id);

        builder.Property(t => t.Id)
            .HasColumnName("id")
            .HasConversion(LedgerConverters.TransactionIdConverter)
            .ValueGeneratedNever();

        builder.Property(t => t.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(100);

        builder.Property(t => t.RequestHash)
            .HasColumnName("request_hash")
            .HasColumnType("char(64)")
            .IsFixedLength();

        builder.Property(t => t.Status)
            .HasColumnName("status")
            .HasConversion<short>()
            // Concurrency token: the posting UPDATE carries `AND status = Pending` — a conditional-update
            // safety net on top of the row's gate lock.
            .IsConcurrencyToken();

        builder.Property(t => t.SourceAccountId)
            .HasColumnName("source_account_id")
            .HasConversion(LedgerConverters.AccountIdConverter);

        builder.Property(t => t.DestinationAccountId)
            .HasColumnName("destination_account_id")
            .HasConversion(LedgerConverters.AccountIdConverter);

        builder.OwnsOne(t => t.Amount, money =>
        {
            money.Property(m => m.Amount).HasColumnName("amount");
            money.Property(m => m.Currency)
                .HasColumnName("currency")
                .HasConversion(LedgerConverters.CurrencyConverter)
                .HasColumnType("char(3)")
                .IsFixedLength();
        });

        builder.Property(t => t.CreatedAt).HasColumnName("created_at");
        builder.Property(t => t.PostedAt).HasColumnName("posted_at");
        builder.Property(t => t.FailureReason).HasColumnName("failure_reason").HasMaxLength(200);

        builder.HasIndex(t => t.IdempotencyKey)
            .IsUnique()
            .HasDatabaseName("ux_transactions_idempotency_key");

        builder.HasIndex(t => t.Status).HasDatabaseName("ix_transactions_status");

        // Two FKs to accounts (source / destination), no inverse navigation.
        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(t => t.SourceAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(t => t.DestinationAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        // Entries are owned by the transaction; the collection is backed by the _entries field.
        builder.HasMany(t => t.Entries)
            .WithOne()
            .HasForeignKey(e => e.TransactionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(t => t.Entries)
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
