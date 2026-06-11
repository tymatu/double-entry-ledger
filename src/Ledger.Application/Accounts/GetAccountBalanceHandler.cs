using Ledger.Application.Abstractions;
using Ledger.Domain.Accounts;
using Ledger.Domain.Common;

namespace Ledger.Application.Accounts;

public sealed record AccountBalance(Guid AccountId, string Currency, long BalanceMinor);

/// <summary>Reads an account's balance: the sum of its entries from posted transactions.</summary>
public sealed class GetAccountBalanceHandler(ILedgerRepository repository)
{
    public async Task<Result<AccountBalance>> HandleAsync(Guid accountId, CancellationToken ct = default)
    {
        var account = await repository.GetAccountAsync(new AccountId(accountId), ct);
        if (account is null)
            return Result.Failure<AccountBalance>(DomainErrors.Account.NotFound);

        var balance = await repository.GetPostedBalanceMinorAsync(account.Id, ct);
        return Result.Success(new AccountBalance(accountId, account.Currency.Code, balance));
    }
}
