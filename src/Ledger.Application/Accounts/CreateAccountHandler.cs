using Ledger.Application.Abstractions;
using Ledger.Domain;
using Ledger.Domain.Accounts;
using Ledger.Domain.Common;

namespace Ledger.Application.Accounts;

public sealed record CreateAccountCommand(string Currency, string Name);

public sealed record AccountSummary(Guid Id, string Currency, string Name, AccountType Type);

/// <summary>Opens a new user account in a given currency.</summary>
public sealed class CreateAccountHandler(ILedgerRepository repository, IClock clock)
{
    public async Task<Result<AccountSummary>> HandleAsync(CreateAccountCommand command, CancellationToken ct = default)
    {
        var currency = Currency.Create(command.Currency);
        if (currency.IsFailure)
            return Result.Failure<AccountSummary>(currency.Error);

        var account = Account.Create(currency.Value, command.Name, clock.UtcNow);
        if (account.IsFailure)
            return Result.Failure<AccountSummary>(account.Error);

        await repository.AddAccountAsync(account.Value, ct);
        await repository.SaveChangesAsync(ct);

        var created = account.Value;
        return Result.Success(new AccountSummary(created.Id.Value, created.Currency.Code, created.Name, created.Type));
    }
}
