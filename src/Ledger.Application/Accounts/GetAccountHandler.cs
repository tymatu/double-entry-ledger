using Ledger.Application.Abstractions;
using Ledger.Domain.Accounts;
using Ledger.Domain.Common;

namespace Ledger.Application.Accounts;

/// <summary>Returns a single account's summary (id, currency, name, type), or NotFound.</summary>
public sealed class GetAccountHandler(ILedgerRepository repository)
{
    public async Task<Result<AccountSummary>> HandleAsync(Guid id, CancellationToken ct = default)
    {
        var account = await repository.GetAccountAsync(new AccountId(id), ct);
        return account is null
            ? Result.Failure<AccountSummary>(DomainErrors.Account.NotFound)
            : Result.Success(new AccountSummary(account.Id.Value, account.Currency.Code, account.Name, account.Type));
    }
}
