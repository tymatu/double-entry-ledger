using Ledger.Application.Common;
using Ledger.Domain;
using Ledger.Domain.Accounts;
using Ledger.Domain.Common;

namespace Ledger.Application.Transfers;

public sealed record TransferCommand(
    Guid SourceAccountId,
    Guid DestinationAccountId,
    long AmountMinor,
    string Currency,
    string IdempotencyKey);

/// <summary>Moves money between two user accounts. Treasury accounts may not take part — use funding for that.</summary>
public sealed class TransferHandler(TransferService transfers)
{
    public async Task<Result<MovementOutcome>> HandleAsync(TransferCommand command, CancellationToken ct = default)
    {
        var currency = Currency.Create(command.Currency);
        if (currency.IsFailure)
            return Result.Failure<MovementOutcome>(currency.Error);
        if (command.AmountMinor <= 0)
            return Result.Failure<MovementOutcome>(DomainErrors.Transfer.NonPositiveAmount);

        var amount = Money.FromMinor(command.AmountMinor, currency.Value);
        var hash = RequestHasher.Hash(
            "transfer", command.SourceAccountId, command.DestinationAccountId, command.AmountMinor, currency.Value.Code);

        return await transfers.ExecuteAsync(
            new AccountId(command.SourceAccountId),
            new AccountId(command.DestinationAccountId),
            amount,
            command.IdempotencyKey,
            hash,
            forbidTreasury: true,
            ct);
    }
}
