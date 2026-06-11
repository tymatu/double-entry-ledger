namespace Ledger.Application.Transfers;

/// <summary>
/// Published when a transfer (or funding) is recorded as <c>Pending</c> and awaits posting. Carries only the
/// transaction id — the consumer re-reads everything under a lock, so the message can't drift from the persisted truth.
/// </summary>
public sealed record TransferRequested(Guid TransactionId);

/// <summary>Stable <c>type</c> tags written to the outbox and the message envelope.</summary>
public static class OutboxEventTypes
{
    public const string TransferRequested = "TransferRequested";
}
