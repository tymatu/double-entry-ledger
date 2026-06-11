using Ledger.Application.Reconciliation;
using Ledger.Domain;
using Ledger.Domain.Accounts;
using Ledger.Domain.Transactions;

namespace Ledger.Application.Abstractions;

/// <summary>Persistence port for the ledger — only the operations the domain needs, not generic CRUD over EF Core.</summary>
public interface ILedgerRepository
{
    Task AddAccountAsync(Account account, CancellationToken ct = default);

    Task<Account?> GetAccountAsync(AccountId id, CancellationToken ct = default);

    Task<IReadOnlyList<Account>> GetAllAccountsAsync(int skip = 0, int take = 100, CancellationToken ct = default);

    Task<Account?> FindTreasuryAsync(Currency currency, CancellationToken ct = default);

    /// <summary>
    /// Locks the accounts <c>FOR UPDATE</c> in id order to serialise concurrent money movements and avoid deadlocks.
    /// Must run inside <see cref="ExecuteInTransactionAsync{T}"/>; locks are held until it commits.
    /// </summary>
    Task<IReadOnlyList<Account>> LockAccountsForUpdateAsync(
        IReadOnlyCollection<AccountId> ids, CancellationToken ct = default);

    Task AddTransactionAsync(Transaction transaction, CancellationToken ct = default);

    Task<Transaction?> FindTransactionByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);

    Task<Transaction?> GetTransactionAsync(TransactionId id, CancellationToken ct = default);

    /// <summary>Gate-locks a transaction row <c>FOR UPDATE</c> so the consumer can post it, serialising concurrent deliveries.</summary>
    Task<Transaction?> LockTransactionForUpdateAsync(TransactionId id, CancellationToken ct = default);

    /// <summary>Queues a domain event for publication in the same transaction as the business change (transactional outbox).</summary>
    Task EnqueueOutboxMessageAsync(string type, string payload, DateTimeOffset occurredAt, CancellationToken ct = default);

    /// <summary>Records an inbound message as processed; inside the posting transaction this makes consumption idempotent.</summary>
    Task RecordInboxMessageAsync(Guid messageId, DateTimeOffset processedAt, CancellationToken ct = default);

    /// <summary>Balance in minor units: sum of the account's entries from posted transactions.</summary>
    Task<long> GetPostedBalanceMinorAsync(AccountId accountId, CancellationToken ct = default);

    Task<IReadOnlyList<Entry>> GetEntriesAsync(AccountId accountId, int skip = 0, int take = 100, CancellationToken ct = default);

    Task<IReadOnlyList<Guid>> GetUserAccountIdsAsync(Currency currency, CancellationToken ct = default);

    /// <summary>Sum of all entries per currency — zero per currency is the global double-entry invariant.</summary>
    Task<IReadOnlyList<CurrencyBalance>> GetEntrySumsByCurrencyAsync(CancellationToken ct = default);

    /// <summary>User accounts with a negative balance — empty in a correct ledger; reported by reconciliation.</summary>
    Task<IReadOnlyList<NegativeAccount>> GetNegativeUserAccountsAsync(CancellationToken ct = default);

    /// <summary>Runs <paramref name="action"/> in one transaction, committing on success and rolling back on any exception.</summary>
    Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken ct = default);

    /// <summary>Persists changes; translates a unique-violation on the idempotency key into <see cref="DuplicateIdempotencyKeyException"/>.</summary>
    Task SaveChangesAsync(CancellationToken ct = default);
}
