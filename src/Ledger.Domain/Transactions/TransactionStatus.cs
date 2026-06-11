namespace Ledger.Domain.Transactions;

/// <summary>Transaction lifecycle. One-way: <c>Pending</c> → <c>Posted</c> or <c>Failed</c>; terminal states never change.</summary>
public enum TransactionStatus
{
    Pending = 0,
    Posted = 1,
    Failed = 2,
}
