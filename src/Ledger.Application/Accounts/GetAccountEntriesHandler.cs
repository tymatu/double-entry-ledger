using Ledger.Application.Abstractions;
using Ledger.Application.Common;
using Ledger.Domain.Accounts;
using Ledger.Domain.Common;

namespace Ledger.Application.Accounts;

public sealed record EntryView(Guid TransactionId, long AmountMinor, string Currency, DateTimeOffset CreatedAt);

/// <summary>Reads a page of an account's ledger history: its entries from posted transactions, oldest first.</summary>
public sealed class GetAccountEntriesHandler(ILedgerRepository repository)
{
    public async Task<Result<IReadOnlyList<EntryView>>> HandleAsync(
        Guid accountId, int? limit = null, int? offset = null, CancellationToken ct = default)
    {
        var account = await repository.GetAccountAsync(new AccountId(accountId), ct);
        if (account is null)
            return Result.Failure<IReadOnlyList<EntryView>>(DomainErrors.Account.NotFound);

        var (skip, take) = Paging.Normalize(limit, offset);
        var entries = await repository.GetEntriesAsync(account.Id, skip, take, ct);
        var views = entries
            .Select(e => new EntryView(e.TransactionId.Value, e.Amount.Amount, e.Amount.Currency.Code, e.CreatedAt))
            .ToList();

        return Result.Success<IReadOnlyList<EntryView>>(views);
    }
}
