using Ledger.Application.Abstractions;
using Ledger.Application.Reconciliation;
using Ledger.Domain;
using Ledger.Domain.Accounts;
using Ledger.Domain.Transactions;
using Ledger.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ledger.Infrastructure.Persistence;

internal sealed class LedgerRepository(LedgerDbContext db) : ILedgerRepository
{
    public async Task AddAccountAsync(Account account, CancellationToken ct = default)
        => await db.Accounts.AddAsync(account, ct);

    public Task<Account?> GetAccountAsync(AccountId id, CancellationToken ct = default)
        => db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);

    public async Task<IReadOnlyList<Account>> GetAllAccountsAsync(int skip = 0, int take = 100, CancellationToken ct = default)
        => await db.Accounts.AsNoTracking()
            .OrderByDescending(a => a.CreatedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public Task<Account?> FindTreasuryAsync(Currency currency, CancellationToken ct = default)
        => db.Accounts.FirstOrDefaultAsync(
            a => a.Type == AccountType.Treasury && a.Currency == currency, ct);

    public async Task<IReadOnlyList<Account>> LockAccountsForUpdateAsync(
        IReadOnlyCollection<AccountId> ids, CancellationToken ct = default)
    {
        // Deterministic lock order (by id) prevents deadlocks between crossing transfers.
        var keys = ids.Select(i => i.Value).Distinct().OrderBy(g => g).ToArray();

        return await db.Accounts
            .FromSql(
                $"SELECT id, type, currency, name, created_at FROM accounts WHERE id = ANY({keys}) ORDER BY id FOR UPDATE")
            .ToListAsync(ct);
    }

    public async Task AddTransactionAsync(Transaction transaction, CancellationToken ct = default)
        => await db.Transactions.AddAsync(transaction, ct);

    public Task<Transaction?> FindTransactionByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
        => db.Transactions.FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, ct);

    public Task<Transaction?> GetTransactionAsync(TransactionId id, CancellationToken ct = default)
        => db.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task<Transaction?> LockTransactionForUpdateAsync(TransactionId id, CancellationToken ct = default)
    {
        var key = id.Value;

        // Gate lock serialising concurrent consumers of the same message. Returned tracked so the
        // status transition and added entries persist on save.
        var rows = await db.Transactions
            .FromSql(
                $@"SELECT id, idempotency_key, request_hash, status, source_account_id,
                          destination_account_id, amount, currency, created_at, posted_at, failure_reason
                   FROM transactions WHERE id = {key} FOR UPDATE")
            .ToListAsync(ct);

        return rows.Count > 0 ? rows[0] : null;
    }

    public async Task EnqueueOutboxMessageAsync(
        string type, string payload, DateTimeOffset occurredAt, CancellationToken ct = default)
        => await db.Set<OutboxMessage>().AddAsync(OutboxMessage.Create(type, payload, occurredAt), ct);

    public async Task RecordInboxMessageAsync(Guid messageId, DateTimeOffset processedAt, CancellationToken ct = default)
        => await db.Set<InboxMessage>().AddAsync(InboxMessage.Create(messageId, processedAt), ct);

    public Task<long> GetPostedBalanceMinorAsync(AccountId accountId, CancellationToken ct = default)
    {
        // Balance = sum of this account's entries from posted transactions (status filter is defence-in-depth).
        return db.Entries
            .Where(e => e.AccountId == accountId)
            .Join(
                db.Transactions.Where(t => t.Status == TransactionStatus.Posted),
                e => e.TransactionId,
                t => t.Id,
                (e, _) => e.Amount.Amount)
            .SumAsync(ct);
    }

    public async Task<IReadOnlyList<Entry>> GetEntriesAsync(AccountId accountId, int skip = 0, int take = 100, CancellationToken ct = default)
        // Only posted transactions' entries count as history (mirrors the balance query).
        => await db.Entries
            .Where(e => e.AccountId == accountId)
            .Join(
                db.Transactions.Where(t => t.Status == TransactionStatus.Posted),
                e => e.TransactionId,
                t => t.Id,
                (e, _) => e)
            .OrderBy(e => e.CreatedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetUserAccountIdsAsync(Currency currency, CancellationToken ct = default)
        => await db.Accounts
            .Where(a => a.Type == AccountType.User && a.Currency == currency)
            .Select(a => a.Id.Value)
            .ToListAsync(ct);

    // Both reconciliation queries count only entries from posted transactions — the same rule as the
    // balance query (GetPostedBalanceMinorAsync), so every balance figure in the system is computed identically.
    public async Task<IReadOnlyList<CurrencyBalance>> GetEntrySumsByCurrencyAsync(CancellationToken ct = default)
        => await db.Database.SqlQuery<CurrencyBalance>(
            $"""
             SELECT e.currency AS "Currency", COALESCE(SUM(e.amount), 0)::bigint AS "EntrySumMinor"
             FROM entries e
             JOIN transactions t ON t.id = e.transaction_id AND t.status = {(short)TransactionStatus.Posted}
             GROUP BY e.currency
             ORDER BY e.currency
             """).ToListAsync(ct);

    public async Task<IReadOnlyList<NegativeAccount>> GetNegativeUserAccountsAsync(CancellationToken ct = default)
        => await db.Database.SqlQuery<NegativeAccount>(
            $"""
             SELECT a.id AS "AccountId", a.currency AS "Currency", COALESCE(SUM(e.amount), 0)::bigint AS "BalanceMinor"
             FROM accounts a
             LEFT JOIN (
                 SELECT e.account_id, e.amount
                 FROM entries e
                 JOIN transactions t ON t.id = e.transaction_id AND t.status = {(short)TransactionStatus.Posted}
             ) e ON e.account_id = a.id
             WHERE a.type = {(short)AccountType.User}
             GROUP BY a.id, a.currency
             HAVING COALESCE(SUM(e.amount), 0) < 0
             """).ToListAsync(ct);

    public async Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await action(ct);   // throws -> dispose rolls back
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ViolatesConstraint(ex, "ux_transactions_idempotency_key"))
        {
            throw new DuplicateIdempotencyKeyException(ex);
        }
        catch (DbUpdateException ex) when (ViolatesConstraint(ex, "pk_inbox_messages"))
        {
            throw new DuplicateInboxMessageException(ex);
        }
    }

    private static bool ViolatesConstraint(DbUpdateException ex, string constraintName)
        => ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        } pg && pg.ConstraintName == constraintName;
}
