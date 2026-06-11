namespace Ledger.Domain.Accounts;

/// <summary>Strongly-typed account identifier — cannot be confused with other ids.</summary>
public readonly record struct AccountId(Guid Value)
{
    public static AccountId New() => new(Guid.NewGuid());

    public override string ToString() => Value.ToString();
}
