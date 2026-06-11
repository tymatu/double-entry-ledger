using Ledger.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace Ledger.Application.Reconciliation;

/// <summary>
/// Verifies the ledger's global invariants: entries sum to zero per currency and no user account is negative.
/// A detector, not a guard — it runs after the fact and logs an error if anything is off, surfacing latent bugs.
/// </summary>
public sealed class ReconcileHandler(ILedgerRepository repository, IClock clock, ILogger<ReconcileHandler> logger)
{
    public async Task<ReconciliationReport> HandleAsync(CancellationToken ct = default)
    {
        var currencyBalances = await repository.GetEntrySumsByCurrencyAsync(ct);
        var negativeAccounts = await repository.GetNegativeUserAccountsAsync(ct);
        var report = new ReconciliationReport(clock.UtcNow, currencyBalances, negativeAccounts);

        if (report.IsBalanced)
        {
            logger.LogInformation(
                "Reconciliation OK: {CurrencyCount} currency/-ies sum to zero, no negative user accounts.",
                currencyBalances.Count);
        }
        else
        {
            logger.LogError(
                "Reconciliation FAILED: imbalances {@Imbalances}; negative user accounts {@NegativeAccounts}.",
                currencyBalances.Where(c => c.EntrySumMinor != 0), negativeAccounts);
        }

        return report;
    }
}
