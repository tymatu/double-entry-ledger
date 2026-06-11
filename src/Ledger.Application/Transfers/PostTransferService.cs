using Ledger.Application.Abstractions;
using Ledger.Domain.Common;
using Ledger.Domain.Transactions;
using Microsoft.Extensions.Logging;

namespace Ledger.Application.Transfers;

/// <summary>How a delivered <c>TransferRequested</c> message resolved — all values are terminal, the message is acked.</summary>
public enum PostTransferResult
{
    Posted,
    Failed,
    AlreadyProcessed,
}

/// <summary>
/// A delivered message references a missing transaction. The outbox row is written in the same transaction as the
/// Pending row, so this is a genuine anomaly: retried, then dead-lettered if it never resolves.
/// </summary>
public sealed class TransactionNotFoundException(Guid transactionId)
    : Exception($"Transaction {transactionId} referenced by a message was not found.");

/// <summary>
/// Posts a pending transaction — the correctness core of the async money path. In one transaction: gate-lock the
/// transaction row, lock both accounts in id order, check funds under the lock, then post or fail and record the
/// inbox message id (idempotent consumption). The status update carries a concurrency token, so it only applies
/// while the transaction is still Pending.
/// </summary>
public sealed class PostTransferService(ILedgerRepository repository, IClock clock, ILogger<PostTransferService> logger)
{
    public async Task<PostTransferResult> ExecuteAsync(Guid transactionId, Guid messageId, CancellationToken ct = default)
    {
        try
        {
            return await repository.ExecuteInTransactionAsync(async innerCt =>
            {
                var transaction = await repository.LockTransactionForUpdateAsync(new TransactionId(transactionId), innerCt);
                if (transaction is null)
                    throw new TransactionNotFoundException(transactionId);

                if (transaction.Status != TransactionStatus.Pending)
                    return PostTransferResult.AlreadyProcessed; // posted/failed by an earlier delivery

                var locked = await repository.LockAccountsForUpdateAsync(
                    [transaction.SourceAccountId, transaction.DestinationAccountId], innerCt);
                var source = locked.First(a => a.Id == transaction.SourceAccountId);

                var outcome = await DecideAndApplyAsync(transaction, source, innerCt);

                // Same transaction as the posting: a duplicate delivery hits this PK and rolls back.
                await repository.RecordInboxMessageAsync(messageId, clock.UtcNow, innerCt);
                await repository.SaveChangesAsync(innerCt);

                return outcome;
            }, ct);
        }
        catch (DuplicateInboxMessageException)
        {
            return PostTransferResult.AlreadyProcessed; // a concurrent copy of this message already committed
        }
    }

    private async Task<PostTransferResult> DecideAndApplyAsync(
        Transaction transaction, Domain.Accounts.Account source, CancellationToken ct)
    {
        // Treasury issues money and may run negative; a user account must have the funds (checked under the lock).
        if (!source.AllowsNegativeBalance)
        {
            var balance = await repository.GetPostedBalanceMinorAsync(source.Id, ct);
            if (balance < transaction.Amount.Amount)
            {
                transaction.Fail(DomainErrors.Transfer.InsufficientFunds.Code);
                logger.LogWarning(
                    "Posting {TransactionId} failed: insufficient funds (balance {BalanceMinor} < amount {AmountMinor}).",
                    transaction.Id.Value, balance, transaction.Amount.Amount);
                return PostTransferResult.Failed;
            }
        }

        transaction.Post(clock.UtcNow);
        return PostTransferResult.Posted;
    }
}
