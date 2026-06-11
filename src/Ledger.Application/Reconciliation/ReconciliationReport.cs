namespace Ledger.Application.Reconciliation;

/// <summary>Sum of all entries in one currency. The double-entry invariant requires this to be zero.</summary>
public sealed record CurrencyBalance(string Currency, long EntrySumMinor);

/// <summary>A user account whose balance is negative — a correctness violation, since only Treasury may go negative.</summary>
public sealed record NegativeAccount(Guid AccountId, string Currency, long BalanceMinor);

/// <summary>
/// Outcome of a reconciliation run. The ledger is healthy when every currency's entries sum to zero (the
/// negative Treasury offsets positive user balances) and no user account is negative.
/// </summary>
public sealed record ReconciliationReport(
    DateTimeOffset RunAt,
    IReadOnlyList<CurrencyBalance> CurrencyBalances,
    IReadOnlyList<NegativeAccount> NegativeUserAccounts)
{
    public bool IsBalanced =>
        CurrencyBalances.All(c => c.EntrySumMinor == 0) && NegativeUserAccounts.Count == 0;
}
