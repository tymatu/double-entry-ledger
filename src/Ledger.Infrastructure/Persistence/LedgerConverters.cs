using Ledger.Domain;
using Ledger.Domain.Accounts;
using Ledger.Domain.Transactions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Ledger.Infrastructure.Persistence;

/// <summary>Value converters mapping domain value objects to primitive columns.</summary>
internal static class LedgerConverters
{
    public static readonly ValueConverter<AccountId, Guid> AccountIdConverter =
        new(id => id.Value, value => new AccountId(value));

    public static readonly ValueConverter<TransactionId, Guid> TransactionIdConverter =
        new(id => id.Value, value => new TransactionId(value));

    // The database only ever stores valid 3-letter codes, so Create(...).Value is safe.
    public static readonly ValueConverter<Currency, string> CurrencyConverter =
        new(currency => currency.Code, code => Currency.Create(code).Value);
}
