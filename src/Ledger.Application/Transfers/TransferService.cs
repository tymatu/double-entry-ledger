using System.Text.Json;
using Ledger.Application.Abstractions;
using Ledger.Domain;
using Ledger.Domain.Accounts;
using Ledger.Domain.Common;
using Ledger.Domain.Transactions;
using Microsoft.Extensions.Logging;

namespace Ledger.Application.Transfers;

/// <summary>The outcome of requesting a movement: the transaction it resolved to and whether it was an idempotent replay.</summary>
public sealed record MovementOutcome(Guid TransactionId, TransactionStatus Status, bool Replayed);

/// <summary>
/// Entry point of a money movement: in one transaction records the intent as a Pending transaction plus a
/// TransferRequested outbox message, then returns; posting happens later in <see cref="PostTransferService"/>.
/// Idempotency is resolved here — known key replays, different payload conflicts, a lost insert race resolves
/// against the winner. Shared by transfers and funding.
/// </summary>
public sealed class TransferService(ILedgerRepository repository, IClock clock, ILogger<TransferService> logger)
{
    public async Task<Result<MovementOutcome>> ExecuteAsync(
        AccountId sourceId,
        AccountId destinationId,
        Money amount,
        string idempotencyKey,
        string requestHash,
        bool forbidTreasury,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            return Result.Failure<MovementOutcome>(DomainErrors.Transfer.IdempotencyKeyRequired);

        // Fast path: a prior request with this key resolves to replay or conflict without writing.
        var existing = await repository.FindTransactionByIdempotencyKeyAsync(idempotencyKey, ct);
        if (existing is not null)
            return Resolve(existing, requestHash);

        try
        {
            return await repository.ExecuteInTransactionAsync(async innerCt =>
            {
                var source = await repository.GetAccountAsync(sourceId, innerCt);
                var destination = await repository.GetAccountAsync(destinationId, innerCt);
                if (source is null || destination is null)
                    return Result.Failure<MovementOutcome>(DomainErrors.Account.NotFound);

                if (forbidTreasury && (source.Type == AccountType.Treasury || destination.Type == AccountType.Treasury))
                    return Result.Failure<MovementOutcome>(DomainErrors.Transfer.TreasuryNotAllowed);

                var pending = Transaction.RequestTransfer(idempotencyKey, requestHash, source, destination, amount, clock.UtcNow);
                if (pending.IsFailure)
                    return Result.Failure<MovementOutcome>(pending.Error);
                var transaction = pending.Value;

                await repository.AddTransactionAsync(transaction, innerCt);

                // Same transaction as the Pending row: the event cannot be lost or published without the row.
                var payload = JsonSerializer.Serialize(new TransferRequested(transaction.Id.Value));
                await repository.EnqueueOutboxMessageAsync(
                    OutboxEventTypes.TransferRequested, payload, clock.UtcNow, innerCt);

                // Unique idempotency index guards against two concurrent identical requests.
                await repository.SaveChangesAsync(innerCt);

                logger.LogInformation(
                    "Requested movement {TransactionId}: {AmountMinor} {Currency} {Source} -> {Destination}.",
                    transaction.Id.Value, amount.Amount, amount.Currency.Code, sourceId.Value, destinationId.Value);

                return Result.Success(new MovementOutcome(transaction.Id.Value, transaction.Status, Replayed: false));
            }, ct);
        }
        catch (DuplicateIdempotencyKeyException)
        {
            // Lost the race for the key — resolve against the now-persisted winner.
            var winner = await repository.FindTransactionByIdempotencyKeyAsync(idempotencyKey, ct);
            return winner is not null
                ? Resolve(winner, requestHash)
                : Result.Failure<MovementOutcome>(DomainErrors.Transfer.IdempotencyConflict);
        }
    }

    private Result<MovementOutcome> Resolve(Transaction existing, string requestHash)
    {
        if (existing.RequestHash == requestHash)
        {
            logger.LogInformation("Idempotent replay of movement {TransactionId} (status {Status}).",
                existing.Id.Value, existing.Status);
            return Result.Success(new MovementOutcome(existing.Id.Value, existing.Status, Replayed: true));
        }

        logger.LogWarning("Idempotency conflict on key {IdempotencyKey}: same key, different payload.",
            existing.IdempotencyKey);
        return Result.Failure<MovementOutcome>(DomainErrors.Transfer.IdempotencyConflict);
    }
}
