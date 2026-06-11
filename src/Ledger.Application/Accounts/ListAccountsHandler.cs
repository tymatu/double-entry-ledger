using Ledger.Application.Abstractions;
using Ledger.Application.Common;

namespace Ledger.Application.Accounts;

/// <summary>Lists a page of accounts (newest first) for the admin UI.</summary>
public sealed class ListAccountsHandler(ILedgerRepository repository)
{
    public async Task<IReadOnlyList<AccountSummary>> HandleAsync(int? limit = null, int? offset = null, CancellationToken ct = default)
    {
        var (skip, take) = Paging.Normalize(limit, offset);
        var accounts = await repository.GetAllAccountsAsync(skip, take, ct);
        return accounts
            .Select(a => new AccountSummary(a.Id.Value, a.Currency.Code, a.Name, a.Type))
            .ToList();
    }
}
