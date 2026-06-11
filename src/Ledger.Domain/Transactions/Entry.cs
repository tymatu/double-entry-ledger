using Ledger.Domain.Accounts;

namespace Ledger.Domain.Transactions;

/// <summary>
/// One side of a posted transaction: a signed change to one account's balance. Append-only, created by
/// <see cref="Transaction.Post"/> and never mutated; exists only for posted transactions.
/// </summary>
public sealed class Entry
{
    public Guid Id { get; }
    public TransactionId TransactionId { get; }
    public AccountId AccountId { get; }
    public Money Amount { get; }
    public DateTimeOffset CreatedAt { get; }

    internal Entry(Guid id, TransactionId transactionId, AccountId accountId, Money amount, DateTimeOffset createdAt)
    {
        Id = id;
        TransactionId = transactionId;
        AccountId = accountId;
        Amount = amount;
        CreatedAt = createdAt;
    }

    // EF Core materialisation only; entries are created by Transaction.Post().
    private Entry()
    {
        Amount = null!;
    }
}
