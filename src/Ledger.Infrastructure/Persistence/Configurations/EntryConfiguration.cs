using Ledger.Domain.Accounts;
using Ledger.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Infrastructure.Persistence.Configurations;

internal sealed class EntryConfiguration : IEntityTypeConfiguration<Entry>
{
    public void Configure(EntityTypeBuilder<Entry> builder)
    {
        builder.ToTable("entries", t =>
            t.HasCheckConstraint("ck_entries_amount_nonzero", "amount <> 0"));

        builder.HasKey(e => e.Id);

        builder.Property(e => e.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(e => e.TransactionId)
            .HasColumnName("transaction_id")
            .HasConversion(LedgerConverters.TransactionIdConverter);

        builder.Property(e => e.AccountId)
            .HasColumnName("account_id")
            .HasConversion(LedgerConverters.AccountIdConverter);

        builder.OwnsOne(e => e.Amount, money =>
        {
            money.Property(m => m.Amount).HasColumnName("amount");
            money.Property(m => m.Currency)
                .HasColumnName("currency")
                .HasConversion(LedgerConverters.CurrencyConverter)
                .HasColumnType("char(3)")
                .IsFixedLength();
        });

        builder.Property(e => e.CreatedAt)
            .HasColumnName("created_at");

        // FK to the account this entry moves (no inverse navigation).
        builder.HasOne<Account>()
            .WithMany()
            .HasForeignKey(e => e.AccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => e.AccountId).HasDatabaseName("ix_entries_account_id");
        builder.HasIndex(e => e.TransactionId).HasDatabaseName("ix_entries_transaction_id");
    }
}
