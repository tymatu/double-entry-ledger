using Ledger.Application.Abstractions;
using Ledger.Domain.Common;
using Ledger.Domain.Transactions;

namespace Ledger.Application.Transfers;

public sealed record TransferStatusView(
    Guid TransactionId,
    string Status,
    long AmountMinor,
    string Currency,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PostedAt,
    string? FailureReason);

/// <summary>Reports the outcome of an async movement: after a <c>202</c> the client polls this for <c>Pending</c>/<c>Posted</c>/<c>Failed</c>.</summary>
public sealed class GetTransferStatusHandler(ILedgerRepository repository)
{
    public async Task<Result<TransferStatusView>> HandleAsync(Guid transactionId, CancellationToken ct = default)
    {
        var transaction = await repository.GetTransactionAsync(new TransactionId(transactionId), ct);
        if (transaction is null)
            return Result.Failure<TransferStatusView>(DomainErrors.Transaction.NotFound);

        return Result.Success(new TransferStatusView(
            transaction.Id.Value,
            transaction.Status.ToString(),
            transaction.Amount.Amount,
            transaction.Amount.Currency.Code,
            transaction.CreatedAt,
            transaction.PostedAt,
            transaction.FailureReason));
    }
}
