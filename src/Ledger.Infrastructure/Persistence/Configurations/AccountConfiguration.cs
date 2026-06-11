using Ledger.Domain.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ledger.Infrastructure.Persistence.Configurations;

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("accounts", t =>
            t.HasCheckConstraint("ck_accounts_type", "type IN (0, 1)")); // User = 0, Treasury = 1
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Id)
            .HasColumnName("id")
            .HasConversion(LedgerConverters.AccountIdConverter)
            .ValueGeneratedNever();

        builder.Property(a => a.Type)
            .HasColumnName("type")
            .HasConversion<short>();

        builder.Property(a => a.Currency)
            .HasColumnName("currency")
            .HasConversion(LedgerConverters.CurrencyConverter)
            .HasColumnType("char(3)")
            .IsFixedLength();

        builder.Property(a => a.Name)
            .HasColumnName("name")
            .HasMaxLength(Account.MaxNameLength);

        builder.Property(a => a.CreatedAt)
            .HasColumnName("created_at");

        // Exactly one Treasury account per currency.
        builder.HasIndex(a => new { a.Type, a.Currency })
            .IsUnique()
            .HasFilter("type = 1")
            .HasDatabaseName("ux_accounts_single_treasury_per_currency");
    }
}
