namespace Ledger.Application.Abstractions;

/// <summary>
/// An insert lost the race for an idempotency key (unique index rejected it). The use case catches this,
/// re-reads the winning transaction, and resolves it to a replay or conflict — it never reaches the API.
/// </summary>
public sealed class DuplicateIdempotencyKeyException(Exception inner)
    : Exception("The idempotency key was already persisted by a concurrent request.", inner);
