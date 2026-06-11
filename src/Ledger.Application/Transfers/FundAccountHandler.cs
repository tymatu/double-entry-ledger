using Ledger.Application.Abstractions;
using Ledger.Application.Common;
using Ledger.Domain;
using Ledger.Domain.Accounts;
using Ledger.Domain.Common;

namespace Ledger.Application.Transfers;

public sealed record FundAccountCommand(
    Guid DestinationAccountId,
    long AmountMinor,
    string Currency,
    string IdempotencyKey);

/// <summary>
/// Issues money into a user account from the currency's Treasury (Treasury → User) — the only way new money
/// enters the ledger. The global balance stays zero because the Treasury goes equally negative.
/// </summary>
public sealed class FundAccountHandler(ILedgerRepository repository, TransferService transfers)
{
    public async Task<Result<MovementOutcome>> HandleAsync(FundAccountCommand command, CancellationToken ct = default)
    {
        var currency = Currency.Create(command.Currency);
        if (currency.IsFailure)
            return Result.Failure<MovementOutcome>(currency.Error);
        if (command.AmountMinor <= 0)
            return Result.Failure<MovementOutcome>(DomainErrors.Transfer.NonPositiveAmount);

        var treasury = await repository.FindTreasuryAsync(currency.Value, ct);
        if (treasury is null)
            return Result.Failure<MovementOutcome>(DomainErrors.Account.NotFound);

        var amount = Money.FromMinor(command.AmountMinor, currency.Value);
        var hash = RequestHasher.Hash(
            "fund", treasury.Id.Value, command.DestinationAccountId, command.AmountMinor, currency.Value.Code);

        // Treasury is allowed as the source here — it is the issuer and may run a negative balance.
        return await transfers.ExecuteAsync(
            treasury.Id,
            new AccountId(command.DestinationAccountId),
            amount,
            command.IdempotencyKey,
            hash,
            forbidTreasury: false,
            ct);
    }
}
