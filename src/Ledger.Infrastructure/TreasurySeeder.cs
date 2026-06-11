using Ledger.Application.Abstractions;
using Ledger.Domain;
using Ledger.Domain.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Ledger.Infrastructure;

/// <summary>
/// Ensures exactly one Treasury account per currency. Idempotent: a pre-check skips already-seeded currencies,
/// and the partial unique index is the final guard against a race.
/// </summary>
public sealed class TreasurySeeder(ILedgerRepository repository, IClock clock, ILogger<TreasurySeeder> logger)
{
    public async Task EnsureAsync(IEnumerable<string> currencyCodes, CancellationToken ct = default)
    {
        foreach (var code in currencyCodes)
        {
            var currency = Currency.Create(code);
            if (currency.IsFailure)
            {
                logger.LogWarning("Skipping invalid treasury currency '{Code}': {Error}", code, currency.Error.Message);
                continue;
            }

            if (await repository.FindTreasuryAsync(currency.Value, ct) is not null)
                continue;

            var account = Account.Create(currency.Value, $"Treasury {currency.Value.Code}", clock.UtcNow, AccountType.Treasury);
            if (account.IsFailure)
                continue;

            try
            {
                await repository.AddAccountAsync(account.Value, ct);
                await repository.SaveChangesAsync(ct);
                logger.LogInformation("Seeded Treasury account for {Currency}.", currency.Value.Code);
            }
            catch (DbUpdateException ex) when (IsSingleTreasuryViolation(ex))
            {
                // A concurrent starter won the race; the unique index already enforced single Treasury.
                logger.LogInformation("Treasury for {Currency} already existed (race).", currency.Value.Code);
            }
        }
    }

    // Only the single-Treasury-per-currency unique violation is an expected race; anything else must surface.
    private static bool IsSingleTreasuryViolation(DbUpdateException ex)
        => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg
        && pg.ConstraintName == "ux_accounts_single_treasury_per_currency";
}
