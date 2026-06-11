using Ledger.Domain.Accounts;

namespace Ledger.Domain.Transactions;

/// <summary>
/// Aggregate root of a money movement. While <c>Pending</c> it holds only the intent and has no entries
/// (affects no balance); entries are materialised only on <see cref="Post"/>.
/// </summary>
public sealed class Transaction
{
    private readonly List<Entry> _entries = [];

    public TransactionId Id { get; }
    public string IdempotencyKey { get; }
    public string RequestHash { get; }
    public TransactionStatus Status { get; private set; }

    // Intent (set while Pending).
    public AccountId SourceAccountId { get; }
    public AccountId DestinationAccountId { get; }
    public Money Amount { get; }

    public IReadOnlyList<Entry> Entries => _entries;
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? PostedAt { get; private set; }
    public string? FailureReason { get; private set; }

    private Transaction(
        TransactionId id,
        string idempotencyKey,
        string requestHash,
        AccountId sourceAccountId,
        AccountId destinationAccountId,
        Money amount,
        DateTimeOffset createdAt)
    {
        Id = id;
        IdempotencyKey = idempotencyKey;
        RequestHash = requestHash;
        SourceAccountId = sourceAccountId;
        DestinationAccountId = destinationAccountId;
        Amount = amount;
        CreatedAt = createdAt;
        Status = TransactionStatus.Pending;
    }

    // EF Core materialisation only; real construction goes through RequestTransfer().
    private Transaction()
    {
        IdempotencyKey = null!;
        RequestHash = null!;
        Amount = null!;
    }

    /// <summary>Creates a pending transfer from its intent. Produces no entries — the balance changes only on <see cref="Post"/>.</summary>
    public static Result<Transaction> RequestTransfer(
        string idempotencyKey,
        string requestHash,
        Account source,
        Account destination,
        Money amount,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return Result.Failure<Transaction>(DomainErrors.Transfer.IdempotencyKeyRequired);
        if (string.IsNullOrWhiteSpace(requestHash))
            return Result.Failure<Transaction>(DomainErrors.Transfer.RequestHashRequired);
        if (!amount.IsPositive)
            return Result.Failure<Transaction>(DomainErrors.Transfer.NonPositiveAmount);
        if (source.Id == destination.Id)
            return Result.Failure<Transaction>(DomainErrors.Transfer.SameAccount);
        if (source.Currency != destination.Currency || amount.Currency != source.Currency)
            return Result.Failure<Transaction>(DomainErrors.Transfer.CurrencyMismatch);

        var transaction = new Transaction(
            TransactionId.New(),
            idempotencyKey,
            requestHash,
            source.Id,
            destination.Id,
            amount,
            now);

        return Result.Success(transaction);
    }

    /// <summary>
    /// Materialises the two balanced entries (debit source, credit destination) and marks it <c>Posted</c>.
    /// The funds check is the caller's responsibility.
    /// </summary>
    public Result Post(DateTimeOffset now)
    {
        if (Status != TransactionStatus.Pending)
            return Result.Failure(DomainErrors.Transaction.NotPending);

        // Each entry gets its own Money instance (not the aggregate's Amount) so EF Core tracks distinct owned objects.
        _entries.Add(new Entry(Guid.NewGuid(), Id, SourceAccountId, Amount.Negate(), now));
        _entries.Add(new Entry(Guid.NewGuid(), Id, DestinationAccountId, Money.FromMinor(Amount.Amount, Amount.Currency), now));

        if (_entries.Sum(e => e.Amount.Amount) != 0)
            throw new InvalidOperationException("Double-entry invariant violated: entries do not sum to zero.");

        Status = TransactionStatus.Posted;
        PostedAt = now;
        return Result.Success();
    }

    /// <summary>Marks the transaction as failed (e.g. insufficient funds). No entries are written.</summary>
    public Result Fail(string reason)
    {
        if (Status != TransactionStatus.Pending)
            return Result.Failure(DomainErrors.Transaction.NotPending);

        Status = TransactionStatus.Failed;
        FailureReason = reason;
        return Result.Success();
    }
}
