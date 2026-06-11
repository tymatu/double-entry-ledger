namespace Ledger.Domain.Accounts;

/// <summary>An account money moves between. No balance field by design — the balance is the sum of its posted entries.</summary>
public sealed class Account
{
    public const int MaxNameLength = 100;

    public AccountId Id { get; }
    public AccountType Type { get; }
    public Currency Currency { get; }
    public string Name { get; }
    public DateTimeOffset CreatedAt { get; }

    private Account(AccountId id, AccountType type, Currency currency, string name, DateTimeOffset createdAt)
    {
        Id = id;
        Type = type;
        Currency = currency;
        Name = name;
        CreatedAt = createdAt;
    }

    // EF Core materialisation only; real construction goes through Create().
    private Account()
    {
        Currency = null!;
        Name = null!;
    }

    /// <summary>Only the Treasury may hold a negative balance (it issues money).</summary>
    public bool AllowsNegativeBalance => Type == AccountType.Treasury;

    public static Result<Account> Create(
        Currency currency,
        string name,
        DateTimeOffset createdAt,
        AccountType type = AccountType.User)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure<Account>(DomainErrors.Account.NameRequired);
        if (name.Trim().Length > MaxNameLength)
            return Result.Failure<Account>(DomainErrors.Account.NameTooLong);

        return Result.Success(new Account(AccountId.New(), type, currency, name.Trim(), createdAt));
    }
}
