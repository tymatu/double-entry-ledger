namespace Ledger.Domain.Accounts;

/// <summary><see cref="User"/> cannot go negative; <see cref="Treasury"/> is the money issuer — the only account allowed a negative balance.</summary>
public enum AccountType
{
    User = 0,
    Treasury = 1,
}
